#pragma once

#include <cstdint>

#ifdef _WIN32
#define AM_CUDA_API extern "C" __declspec(dllexport)
#else
#define AM_CUDA_API extern "C" __attribute__((visibility("default")))
#endif

// All exported functions except am_cuda_destroy return one of these status codes.
// The last error belongs to the calling OS thread; copy it before another API call.
enum AmCudaStatus : int
{
    AM_CUDA_OK = 0,
    AM_CUDA_INVALID_ARGUMENT = 1,
    AM_CUDA_RUNTIME_ERROR = 2,
    AM_CUDA_DISTANCE_OVERFLOW = 3,
    AM_CUDA_INTERNAL_ERROR = 4
};

AM_CUDA_API int am_cuda_device_name(int deviceOrdinal, char* output, int capacity);
AM_CUDA_API int am_cuda_last_error(char* output, int capacity);
AM_CUDA_API int am_cuda_create_graph(int nodeCount, int edgeCount,
    const int* rowOffsets, const int* destinations, const std::int64_t* costs,
    int deviceOrdinal, void** output);
AM_CUDA_API int am_cuda_begin_source(void* context, int source);
AM_CUDA_API int am_cuda_begin_sources(void* context, const int* sources, int sourceCount);
// A bounded amount of GPU work lets the managed caller check cancellation.
AM_CUDA_API int am_cuda_step(void* context, int maximumRounds, int* completed);
AM_CUDA_API int am_cuda_copy_result(void* context, std::int64_t* distances, int* predecessors);
AM_CUDA_API int am_cuda_copy_batch_result(void* context, std::int64_t* distances, int* predecessors, int elementCount);
AM_CUDA_API void am_cuda_destroy(void* context);
