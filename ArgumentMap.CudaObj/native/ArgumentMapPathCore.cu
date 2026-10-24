#include "ArgumentMapPathCore.h"
#include <cuda_runtime.h>
#include <algorithm>
#include <climits>
#include <cstring>
#include <limits>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

namespace
{
constexpr int ThreadCount = 256;
constexpr std::int64_t Infinity = (std::numeric_limits<std::int64_t>::max)();
static_assert(sizeof(int) == 4 && sizeof(std::int64_t) == 8, "Unexpected ABI integer sizes");
thread_local std::string lastError;

struct Failure : std::runtime_error
{
    int status;
    Failure(int statusValue, const std::string& message) : std::runtime_error(message), status(statusValue) {}
};

void checkCuda(cudaError_t status, const char* operation)
{
    if (status != cudaSuccess)
        throw Failure(AM_CUDA_RUNTIME_ERROR, std::string(operation) + ": " + cudaGetErrorString(status));
}

void require(bool condition, const char* message)
{
    if (!condition) throw Failure(AM_CUDA_INVALID_ARGUMENT, message);
}

template<class Action> int invoke(Action action) noexcept
{
    try
    {
        lastError.clear();
        action();
        return AM_CUDA_OK;
    }
    catch (const Failure& error) { lastError = error.what(); return error.status; }
    catch (const std::exception& error) { lastError = error.what(); return AM_CUDA_INTERNAL_ERROR; }
    catch (...) { lastError = "Unknown native CUDA error"; return AM_CUDA_INTERNAL_ERROR; }
}

void copyText(const std::string& value, char* output, int capacity)
{
    require(output != nullptr && capacity > 0, "A nonempty output buffer is required");
    const auto count = (std::min)(value.size(), static_cast<std::size_t>(capacity - 1));
    std::memcpy(output, value.data(), count);
    output[count] = '\0';
}

template<class T> void allocate(T*& output, std::size_t count)
{
    if (count == 0) return;
    require(count <= (std::numeric_limits<std::size_t>::max)() / sizeof(T), "Device allocation size overflow");
    checkCuda(cudaMalloc(reinterpret_cast<void**>(&output), count * sizeof(T)), "cudaMalloc");
}

template<class T> void upload(T* output, const T* input, std::size_t count)
{
    if (count != 0)
        checkCuda(cudaMemcpy(output, input, count * sizeof(T), cudaMemcpyHostToDevice), "Upload graph");
}

struct GraphContext
{
    int device = 0;
    int nodeCount = 0;
    int edgeCount = 0;
    int* offsets = nullptr;
    int* destinations = nullptr;
    std::int64_t* costs = nullptr;
    std::int64_t* distances = nullptr;
    int* predecessors = nullptr;
    unsigned char* passed = nullptr;
    std::int64_t* remaining = nullptr;
    std::int64_t* elapsed = nullptr;
    int* arrivals = nullptr;
    int* state = nullptr; // 0 = running, 1 = completed, 2 = distance overflow
    int* sources = nullptr;
    int sourceCount = 0;
    bool rowStarted = false;
    bool rowCompleted = false;

    void releaseRows() noexcept
    {
        rowStarted = false;
        rowCompleted = false;
        sourceCount = 0;
        if (sources) cudaFree(sources);
        if (state) cudaFree(state);
        if (passed) cudaFree(passed);
        if (remaining) cudaFree(remaining);
        if (elapsed) cudaFree(elapsed);
        if (arrivals) cudaFree(arrivals);
        if (predecessors) cudaFree(predecessors);
        if (distances) cudaFree(distances);
        sources = nullptr; state = nullptr; passed = nullptr; predecessors = nullptr; distances = nullptr;
        remaining = nullptr; elapsed = nullptr; arrivals = nullptr;
    }

    ~GraphContext() noexcept
    {
        // A context may have been created on a different managed thread.
        cudaSetDevice(device);
        releaseRows();
        if (costs) cudaFree(costs);
        if (destinations) cudaFree(destinations);
        if (offsets) cudaFree(offsets);
    }
};

GraphContext& getContext(void* pointer)
{
    require(pointer != nullptr, "Graph context is null");
    auto& graph = *static_cast<GraphContext*>(pointer);
    checkCuda(cudaSetDevice(graph.device), "Select CUDA device");
    return graph;
}

__global__ void initializeRows(int count, int edgeCount, const std::int64_t* costs,
    const int* sources, std::int64_t* distances, int* predecessors, unsigned char* passed,
    std::int64_t* remaining, std::int64_t* elapsed)
{
    const auto base = static_cast<std::size_t>(blockIdx.x) * count;
    distances += base; predecessors += base; passed += base;
    const int source = sources[blockIdx.x];
    for (std::int64_t index = threadIdx.x; index < count; index += blockDim.x)
    {
        distances[index] = index == source ? 0 : Infinity;
        predecessors[index] = index == source ? -2 : -1;
        passed[index] = index == source ? 1 : 0;
    }
    for (std::int64_t edge = threadIdx.x; edge < edgeCount; edge += blockDim.x)
        remaining[static_cast<std::size_t>(blockIdx.x) * edgeCount + edge] = costs[edge];
    if (threadIdx.x == 0) elapsed[blockIdx.x] = 0;
}

// Port of the old MCal CalculateMinStep -> Reduce -> Copy propagation model.
// A passed node activates its outgoing timers. Reduce the minimum remaining timer
// from every active edge, then mark ALL simultaneous arrivals and propagate again.
// Zero-time Cross transfers run through the same phases without advancing time.
// Each block owns one source row and its independent remaining-time state.
__global__ void advanceRow(int count, int edgeCount, const int* offsets, const int* destinations,
    std::int64_t* distances, int* predecessors, unsigned char* passed,
    std::int64_t* remaining, std::int64_t* elapsed, int* arrivals, int* state, int maximumRounds)
{
    const auto base = static_cast<std::size_t>(blockIdx.x) * count;
    distances += base; predecessors += base; passed += base; arrivals += base;
    if (edgeCount > 0) remaining += static_cast<std::size_t>(blockIdx.x) * edgeCount;
    elapsed += blockIdx.x; state += blockIdx.x;
    if (*state != 0) return; // Uniform per-block exit; other source rows keep running.
    __shared__ std::int64_t minimumRemaining[ThreadCount];
    const int thread = threadIdx.x;

    for (int round = 0; round < maximumRounds; ++round)
    {
        std::int64_t minimum = Infinity;
        for (std::int64_t node = thread; node < count; node += ThreadCount)
        {
            arrivals[node] = INT_MAX;
            if (!passed[node]) continue;
            for (std::int64_t edge = offsets[node]; edge < offsets[node + 1]; ++edge)
                if (!passed[destinations[edge]] && remaining[edge] < minimum)
                    minimum = remaining[edge];
        }
        minimumRemaining[thread] = minimum;
        __syncthreads();
        for (int stride = ThreadCount / 2; stride > 0; stride /= 2)
        {
            if (thread < stride && minimumRemaining[thread + stride] < minimumRemaining[thread])
                minimumRemaining[thread] = minimumRemaining[thread + stride];
            __syncthreads();
        }
        const auto step = minimumRemaining[0];
        if (step == Infinity)
        {
            if (thread == 0) *state = 1; // No active edge remains; disconnected nodes stay -1.
            return;
        }
        if (step >= Infinity - *elapsed)
        {
            if (thread == 0) *state = 2;
            return;
        }
        // All threads must finish the overflow check before thread zero changes elapsed.
        __syncthreads();
        if (thread == 0) *elapsed += step;
        __syncthreads();
        for (std::int64_t node = thread; node < count; node += ThreadCount)
        {
            if (!passed[node]) continue;
            for (std::int64_t edge = offsets[node]; edge < offsets[node + 1]; ++edge)
            {
                const int target = destinations[edge];
                if (passed[target]) continue;
                remaining[edge] -= step;
                if (remaining[edge] == 0) atomicMin(&arrivals[target], static_cast<int>(node));
            }
        }
        __syncthreads();
        // Resolve old concurrent predecessor writes deterministically, using only
        // nodes passed BEFORE this phase. This prevents zero-time predecessor cycles.
        for (std::int64_t node = thread; node < count; node += ThreadCount)
            if (arrivals[node] != INT_MAX)
            {
                passed[node] = 1;
                distances[node] = *elapsed;
                predecessors[node] = arrivals[node];
            }
        __syncthreads();
    }
}
}

int am_cuda_device_name(int deviceOrdinal, char* output, int capacity)
{
    return invoke([&]
    {
        require(deviceOrdinal >= 0, "CUDA device ordinal must be nonnegative");
        cudaDeviceProp properties{};
        checkCuda(cudaGetDeviceProperties(&properties, deviceOrdinal), "Get CUDA device properties");
        checkCuda(cudaSetDevice(deviceOrdinal), "Select CUDA device");
        copyText(properties.name, output, capacity);
    });
}

int am_cuda_last_error(char* output, int capacity)
{
    if (output == nullptr || capacity <= 0) return AM_CUDA_INVALID_ARGUMENT;
    copyText(lastError, output, capacity);
    return AM_CUDA_OK;
}

int am_cuda_create_graph(int nodeCount, int edgeCount, const int* rowOffsets,
    const int* destinations, const std::int64_t* costs, int deviceOrdinal, void** output)
{
    if (output != nullptr) *output = nullptr;
    return invoke([&]
    {
        require(output != nullptr, "Output context is required");
        require(nodeCount > 0 && nodeCount < INT_MAX, "Node count must be between 1 and INT_MAX - 1");
        require(edgeCount >= 0 && rowOffsets != nullptr, "Invalid CSR graph dimensions");
        require(edgeCount == 0 || (destinations != nullptr && costs != nullptr), "Missing CSR edges");
        require(rowOffsets[0] == 0 && rowOffsets[nodeCount] == edgeCount, "CSR offsets must cover all edges");
        for (int node = 0; node < nodeCount; ++node)
            require(rowOffsets[node] >= 0 && rowOffsets[node] <= rowOffsets[node + 1], "CSR offsets are not sorted");
        for (int edge = 0; edge < edgeCount; ++edge)
        {
            require(destinations[edge] >= 0 && destinations[edge] < nodeCount, "Edge destination is out of range");
            require(costs[edge] >= 0 && costs[edge] < Infinity, "Edge costs must be finite nonnegative int64 values");
        }
        require(deviceOrdinal >= 0, "CUDA device ordinal must be nonnegative");
        checkCuda(cudaSetDevice(deviceOrdinal), "Select CUDA device");
        auto graph = std::make_unique<GraphContext>();
        graph->device = deviceOrdinal;
        graph->nodeCount = nodeCount;
        graph->edgeCount = edgeCount;
        allocate(graph->offsets, static_cast<std::size_t>(nodeCount) + 1);
        allocate(graph->destinations, edgeCount);
        allocate(graph->costs, edgeCount);
        upload(graph->offsets, rowOffsets, static_cast<std::size_t>(nodeCount) + 1);
        upload(graph->destinations, destinations, edgeCount);
        upload(graph->costs, costs, edgeCount);
        *output = graph.release();
    });
}

int am_cuda_begin_source(void* context, int source)
{
    return am_cuda_begin_sources(context, &source, 1);
}

int am_cuda_begin_sources(void* context, const int* sources, int sourceCount)
{
    return invoke([&]
    {
        auto& graph = getContext(context);
        require(sources != nullptr && sourceCount > 0, "A nonempty source batch is required");
        require(static_cast<std::int64_t>(sourceCount) * graph.nodeCount <= INT_MAX, "Source batch is too large; reduce batch size");
        require(static_cast<std::int64_t>(sourceCount) * graph.edgeCount <= INT_MAX, "Edge timer batch is too large; reduce batch size");
        for (int i = 0; i < sourceCount; ++i)
            require(sources[i] >= 0 && sources[i] < graph.nodeCount, "Source node is out of range");
        graph.rowStarted = false;
        graph.rowCompleted = false;
        if (graph.sourceCount != sourceCount)
        {
            graph.releaseRows();
            const auto cells = static_cast<std::size_t>(graph.nodeCount) * sourceCount;
            allocate(graph.distances, cells); allocate(graph.predecessors, cells); allocate(graph.passed, cells);
            allocate(graph.arrivals, cells); allocate(graph.elapsed, sourceCount);
            allocate(graph.remaining, static_cast<std::size_t>(graph.edgeCount) * sourceCount);
            allocate(graph.state, sourceCount); allocate(graph.sources, sourceCount);
            graph.sourceCount = sourceCount;
        }
        upload(graph.sources, sources, sourceCount);
        checkCuda(cudaMemset(graph.state, 0, static_cast<std::size_t>(sourceCount) * sizeof(int)), "Initialize row states");
        initializeRows<<<sourceCount, ThreadCount>>>(graph.nodeCount, graph.edgeCount, graph.costs, graph.sources,
            graph.distances, graph.predecessors, graph.passed, graph.remaining, graph.elapsed);
        checkCuda(cudaGetLastError(), "Launch row initialization");
        checkCuda(cudaDeviceSynchronize(), "Initialize source row");
        graph.rowStarted = true;
    });
}

int am_cuda_step(void* context, int maximumRounds, int* completed)
{
    if (completed != nullptr) *completed = 0;
    return invoke([&]
    {
        auto& graph = getContext(context);
        require(completed != nullptr && maximumRounds > 0, "Invalid step arguments");
        require(graph.rowStarted, "Begin a source row before advancing it");
        if (graph.rowCompleted) { *completed = 1; return; }
        advanceRow<<<graph.sourceCount, ThreadCount>>>(graph.nodeCount, graph.edgeCount, graph.offsets, graph.destinations,
            graph.distances, graph.predecessors, graph.passed, graph.remaining, graph.elapsed, graph.arrivals, graph.state, maximumRounds);
        checkCuda(cudaGetLastError(), "Launch remaining-time propagation");
        std::vector<int> states(graph.sourceCount);
        checkCuda(cudaMemcpy(states.data(), graph.state, states.size() * sizeof(int), cudaMemcpyDeviceToHost), "Read propagation states");
        if (std::find(states.begin(), states.end(), 2) != states.end())
        {
            graph.rowStarted = false;
            throw Failure(AM_CUDA_DISTANCE_OVERFLOW, "A reachable node's shortest distance reaches or exceeds Int64.MaxValue (reserved for infinity)");
        }
        graph.rowCompleted = std::all_of(states.begin(), states.end(), [](int state) { return state == 1; });
        *completed = graph.rowCompleted ? 1 : 0;
    });
}

int am_cuda_copy_result(void* context, std::int64_t* distances, int* predecessors)
{
    return invoke([&]
    {
        auto& graph = getContext(context);
        require(graph.sourceCount == 1, "Use batch result API for multiple sources");
        require(graph.rowCompleted, "The source row has not finished");
        require(distances != nullptr && predecessors != nullptr, "Output arrays are required");
        checkCuda(cudaMemcpy(distances, graph.distances, static_cast<std::size_t>(graph.nodeCount) * sizeof(std::int64_t), cudaMemcpyDeviceToHost), "Read distances");
        checkCuda(cudaMemcpy(predecessors, graph.predecessors, static_cast<std::size_t>(graph.nodeCount) * sizeof(int), cudaMemcpyDeviceToHost), "Read predecessors");
    });
}

int am_cuda_copy_batch_result(void* context, std::int64_t* distances, int* predecessors, int elementCount)
{
    return invoke([&]
    {
        auto& graph = getContext(context);
        require(graph.rowCompleted, "The source batch has not finished");
        require(distances != nullptr && predecessors != nullptr, "Output arrays are required");
        require(static_cast<std::int64_t>(graph.nodeCount) * graph.sourceCount == elementCount, "Wrong batch result length");
        checkCuda(cudaMemcpy(distances, graph.distances, static_cast<std::size_t>(elementCount) * sizeof(std::int64_t), cudaMemcpyDeviceToHost), "Read batch distances");
        checkCuda(cudaMemcpy(predecessors, graph.predecessors, static_cast<std::size_t>(elementCount) * sizeof(int), cudaMemcpyDeviceToHost), "Read batch predecessors");
    });
}

void am_cuda_destroy(void* context)
{
    delete static_cast<GraphContext*>(context);
}
