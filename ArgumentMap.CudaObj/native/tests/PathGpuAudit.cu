// Test executable only. Links the original MCal.cu as a reference, never a production DLL.
#include "../ArgumentMapPathCore.h"
#include "MCal.cuh"
#include <algorithm>
#include <cstdint>
#include <iostream>
#include <limits>
#include <memory>
#include <random>
#include <stdexcept>
#include <string>
#include <vector>

using Time = std::int64_t;
constexpr Time Inf = (std::numeric_limits<Time>::max)();
constexpr int OldInf = 60000 * 1000;
struct Edge { int to; Time cost; };
using Graph = std::vector<std::vector<Edge>>;
struct Row { std::vector<Time> distance; std::vector<int> previous; };
static int checkedRows = 0, checkedTargets = 0, oldRows = 0, predecessorDifferences = 0;

void demand(bool value, const std::string& message)
{
    if (!value) throw std::runtime_error(message);
}
void check(int status)
{
    if (status == AM_CUDA_OK) return;
    char message[2048]; am_cuda_last_error(message, sizeof(message));
    throw std::runtime_error(message);
}
struct Context
{
    void* pointer = nullptr;
    explicit Context(const Graph& graph)
    {
        std::vector<int> offsets{0}, destinations;
        std::vector<Time> costs;
        for (const auto& edges : graph)
        {
            for (const auto& edge : edges) { destinations.push_back(edge.to); costs.push_back(edge.cost); }
            offsets.push_back(static_cast<int>(destinations.size()));
        }
        check(am_cuda_create_graph(static_cast<int>(graph.size()), static_cast<int>(costs.size()),
            offsets.data(), destinations.data(), costs.data(), 0, &pointer));
    }
    ~Context() { am_cuda_destroy(pointer); }
};

std::vector<Row> solve(Context& context, int n, const std::vector<int>& sources)
{
    check(am_cuda_begin_sources(context.pointer, sources.data(), static_cast<int>(sources.size())));
    int done = 0, steps = 0;
    while (!done)
    {
        check(am_cuda_step(context.pointer, 17, &done));
        demand(++steps <= n + 2, "New solver did not terminate");
    }
    std::vector<Time> distances(n * sources.size());
    std::vector<int> predecessors(n * sources.size());
    check(am_cuda_copy_batch_result(context.pointer, distances.data(), predecessors.data(), static_cast<int>(distances.size())));
    std::vector<Row> rows;
    for (std::size_t i = 0; i < sources.size(); ++i)
        rows.push_back({{distances.begin() + i*n, distances.begin() + (i+1)*n},
            {predecessors.begin() + i*n, predecessors.begin() + (i+1)*n}});
    return rows;
}

// Independent all-pairs dynamic programming checks both propagation implementations.
std::vector<std::vector<Time>> floyd(const Graph& graph)
{
    const int n = static_cast<int>(graph.size());
    std::vector<std::vector<Time>> distance(n, std::vector<Time>(n, Inf));
    for (int from = 0; from < n; ++from)
    {
        distance[from][from] = 0;
        for (const auto& edge : graph[from]) distance[from][edge.to] = (std::min)(distance[from][edge.to], edge.cost);
    }
    for (int via = 0; via < n; ++via)
    for (int from = 0; from < n; ++from)
    for (int to = 0; to < n; ++to)
        if (distance[from][via] != Inf && distance[via][to] < Inf - distance[from][via])
            distance[from][to] = (std::min)(distance[from][to], distance[from][via] + distance[via][to]);
    return distance;
}

Time predecessorCost(const Graph& graph, const std::vector<int>& previous, int source, int target)
{
    if (previous[target] == -1) return Inf;
    std::vector<bool> seen(graph.size());
    Time cost = 0;
    for (int current = target; current != source;)
    {
        demand(current >= 0 && current < static_cast<int>(graph.size()) && !seen[current], "Invalid/cyclic predecessor chain");
        seen[current] = true;
        const int parent = previous[current];
        demand(parent >= 0 && parent < static_cast<int>(graph.size()), "Predecessor chain does not reach source");
        auto edge = std::find_if(graph[parent].begin(), graph[parent].end(), [&](Edge e) { return e.to == current; });
        demand(edge != graph[parent].end(), "Predecessor uses forbidden edge");
        demand(edge->cost < Inf - cost, "Predecessor distance overflow");
        cost += edge->cost; current = parent;
    }
    demand(previous[source] == -2, "Source marker overwritten");
    return cost;
}

void validate(const Graph& graph, int source, const Row& row, const std::vector<Time>& expected)
{
    demand(row.distance == expected, "New CUDA differs from independent shortest-distance oracle");
    for (int target = 0; target < static_cast<int>(graph.size()); ++target)
    {
        demand(predecessorCost(graph, row.previous, source, target) == expected[target], "Invalid shortest predecessor path");
        ++checkedTargets;
    }
    ++checkedRows;
}

struct OldFixture
{
    std::string name;
    std::vector<int> previous, next, direct, switches, fp;
    Graph graph() const
    {
        Graph result(previous.size());
        for (int i = 0; i < static_cast<int>(result.size()); ++i)
        {
            if (previous[i] < OldInf) result[i].push_back({i-1, previous[i]});
            if (next[i] < OldInf) result[i].push_back({i+1, next[i]});
            if (direct[i] >= 0 && switches[i]) result[i].push_back({direct[i], 0});
        }
        return result;
    }
};
OldFixture fixture(std::string name, int count)
{
    return {name, std::vector<int>(count, OldInf), std::vector<int>(count, OldInf),
        std::vector<int>(count, -1), std::vector<int>(count, 0), {}};
}
void connect(OldFixture& f, int from, int cost, bool reverse = true)
{
    f.next[from] = cost;
    if (reverse) f.previous[from+1] = cost;
}

void compareOld(const OldFixture& f)
{
    const auto graph = f.graph();
    const auto oracle = floyd(graph);
    const int n = static_cast<int>(graph.size());
    Context context(graph);
    for (int batchSize : {1, 2, 40})
    for (int start = 0; start < static_cast<int>(f.fp.size()); start += batchSize)
    {
        const int end = (std::min)(start + batchSize, static_cast<int>(f.fp.size()));
        const int rows = end - start, cells = rows*n;
        std::vector<int> sources(f.fp.begin()+start, f.fp.begin()+end);
        std::vector<int> left(cells*3), last(cells, -1), targets(cells), minStep(cells, OldInf);
        std::unique_ptr<bool[]> success(new bool[rows]());
        auto direct = f.direct, switches = f.switches;
        for (int r = 0; r < rows; ++r)
        for (int i = 0; i < n; ++i)
        {
            left[(r*n+i)*3] = i == sources[r] ? 1 : 0;
            left[(r*n+i)*3+1] = f.previous[i]; left[(r*n+i)*3+2] = f.next[i];
            if (i == sources[r]) last[r*n+i] = -2;
            else targets[r*n+i] = std::find(f.fp.begin(), f.fp.end(), i) != f.fp.end() ? 1 : 0;
        }
        // This is the original class constructor, compiled unchanged from the old .cu.
        MCal legacy(left.data(), n, cells, direct.data(), switches.data(), last.data(), targets.data(), minStep.data(), success.get());
        const auto actual = solve(context, n, sources);
        for (int r = 0; r < rows; ++r)
        {
            demand(success[r], "Old CUDA did not finish its FP targets");
            validate(graph, sources[r], actual[r], oracle[sources[r]]);
            std::vector<int> oldLast(last.begin()+r*n, last.begin()+(r+1)*n);
            for (int target : f.fp)
            {
                demand(predecessorCost(graph, oldLast, sources[r], target) == oracle[sources[r]][target],
                    f.name + ": old CUDA predecessor is not a shortest route");
                if (oldLast[target] != actual[r].previous[target]) ++predecessorDifferences;
            }
            ++oldRows;
        }
    }
    std::cout << "old/new/oracle passed: " << f.name << std::endl;
}

void legacyComparisons()
{
    auto line = fixture("bidirectional line", 17);
    for (int i = 0; i < 16; ++i) connect(line, i, 11 + i*7);
    for (int i = 0; i < 17; ++i) line.fp.push_back(i);
    compareOld(line);
    auto cross = fixture("CrossState=1 two roads", 6);
    connect(cross, 0, 17); connect(cross, 1, 31); connect(cross, 3, 23); connect(cross, 4, 47);
    cross.direct[1] = 4; cross.direct[4] = 1; cross.switches[1] = cross.switches[4] = 1;
    cross.fp = {5, 0, 3, 2}; compareOld(cross);
    auto loop = fixture("CrossState=2 and 3 directional transfers", 8);
    for (int i : {0, 1, 2, 4, 5, 6}) connect(loop, i, 19+i*13);
    loop.direct[1] = 5; loop.direct[5] = 1; loop.switches[1] = 1;
    loop.direct[2] = 6; loop.direct[6] = 2; loop.switches[6] = 1;
    loop.fp = {0, 3, 4, 7}; compareOld(loop);
}

void newStress()
{
    std::mt19937 random(892131);
    for (int sample = 0; sample < 24; ++sample)
    {
        int n = 3 + random()%35;
        Graph graph(n);
        for (int from = 0; from < n; ++from)
        for (int to = 0; to < n; ++to)
            if (from != to && random()%6 == 0)
                graph[from].push_back({to, random()%5 == 0 ? 0 : static_cast<Time>(random()%999 + (sample%2 ? 3000000000LL : 1))});
        Context context(graph);
        auto oracle = floyd(graph);
        for (int size : {1, 2, 7, 40, 95})
        {
            std::vector<int> sources;
            for (int i = 0; i < size; ++i) sources.push_back(random()%n);
            auto rows = solve(context, n, sources);
            for (int i = 0; i < size; ++i) validate(graph, sources[i], rows[i], oracle[sources[i]]);
        }
    }
    for (int n : {255, 256, 257, 513, 1025})
    {
        Graph graph(n);
        for (int i = 0; i < n-1; ++i) graph[i].push_back({i+1, 3000000000LL});
        Context context(graph);
        std::vector<int> sources{n-1, 0, n/2, 0};
        auto rows = solve(context, n, sources);
        for (int i = 0; i < static_cast<int>(sources.size()); ++i)
        {
            std::vector<Time> expected(n, Inf);
            for (int target = sources[i]; target < n; ++target) expected[target] = (target-sources[i])*3000000000LL;
            validate(graph, sources[i], rows[i], expected);
        }
    }
    Graph overflow(3); overflow[0].push_back({1, Inf-1}); overflow[1].push_back({2, 1});
    Context context(overflow);
    int sources[]{2, 0}, done = 0;
    check(am_cuda_begin_sources(context.pointer, sources, 2));
    demand(am_cuda_step(context.pointer, 128, &done) == AM_CUDA_DISTANCE_OVERFLOW, "Overflow batch was accepted");
    auto recovered = solve(context, 3, {1, 2});
    demand(recovered[0].distance[2] == 1 && recovered[1].previous[2] == -2, "Recovery after overflow failed");
}

int main(int argc, char** argv)
{
    try
    {
        const std::string mode = argc > 1 ? argv[1] : "--new";
        demand(mode == "--new" || mode == "--compare", "Use --new or --compare");
        if (mode == "--compare") legacyComparisons(); else newStress();
        std::cout << "PASS rows=" << checkedRows << " targets=" << checkedTargets
            << " oldRows=" << oldRows << " differentFpPredecessors=" << predecessorDifferences << std::endl;
        return 0;
    }
    catch (const std::exception& error) { std::cerr << "FAIL " << error.what() << std::endl; return 1; }
}
