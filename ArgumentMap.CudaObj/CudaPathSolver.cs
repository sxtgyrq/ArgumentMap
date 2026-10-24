using System.Runtime.InteropServices;
using System.Text;

namespace ArgumentMap.CudaObj;

/// <summary>
/// Legacy remaining-time propagation on a CUDA device. A graph is an immutable snapshot:
/// its CSR arrays stay on the device until a different graph instance is supplied.
/// </summary>
public sealed class CudaPathSolver : IBatchedPathSolver
{
    private const int PropagationRoundsPerStep = 128;
    private readonly object _gate = new();
    private readonly int _deviceOrdinal;
    private NativeApi? _api;
    private IntPtr _context;
    private PathGraph? _graph;

    public string Name { get; }

    public CudaPathSolver(int deviceOrdinal = 0)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("CUDA 后端需要 Windows x64 进程。");
        if (deviceOrdinal < 0)
            throw new ArgumentOutOfRangeException(nameof(deviceOrdinal));

        _deviceOrdinal = deviceOrdinal;
        var libraryPath = Path.Combine(AppContext.BaseDirectory, "ArgumentMapPathCore.dll");
        if (!File.Exists(libraryPath))
            throw new DllNotFoundException($"找不到 CUDA 后端：{libraryPath}。请先运行 Build-Cuda.ps1，再重新构建程序。");

        var api = new NativeApi(libraryPath);
        try
        {
            var deviceName = new byte[512];
            api.Check(api.DeviceName(deviceOrdinal, deviceName, deviceName.Length));
            Name = $"CUDA ({Decode(deviceName)}) / Int64 remaining-time propagation";
            _api = api;
        }
        catch
        {
            api.Dispose();
            throw;
        }
    }

    public PathRow Solve(PathGraph graph, int source, CancellationToken cancellationToken = default)
        => SolveBatch(graph, [source], cancellationToken)[0];

    public PathRow[] SolveBatch(PathGraph graph, int[] sources, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(sources);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var api = _api ?? throw new ObjectDisposedException(nameof(CudaPathSolver));
            cancellationToken.ThrowIfCancellationRequested();
            if (sources.Length == 0) throw new ArgumentException("起点批次不能为空。", nameof(sources));
            foreach (var source in sources)
                if (source < 0 || source >= graph.Nodes.Length) throw new ArgumentOutOfRangeException(nameof(sources));
            var cells = checked(graph.Nodes.Length * sources.Length);
            if (cells > Array.MaxLength) throw new ArgumentException("批次过大，请减小并行计算数量。", nameof(sources));

            EnsureGraph(api, graph, cancellationToken);
            api.Check(api.BeginSources(_context, sources, sources.Length));
            int completed;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                api.Check(api.Step(_context, PropagationRoundsPerStep, out completed));
            } while (completed == 0);

            cancellationToken.ThrowIfCancellationRequested();
            var distances = new long[cells];
            var predecessors = new int[cells];
            api.Check(api.CopyBatchResult(_context, distances, predecessors, cells));
            cancellationToken.ThrowIfCancellationRequested();
            var rows = new PathRow[sources.Length];
            for (var i = 0; i < rows.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rows[i] = new(distances.AsSpan(i * graph.Nodes.Length, graph.Nodes.Length).ToArray(),
                    predecessors.AsSpan(i * graph.Nodes.Length, graph.Nodes.Length).ToArray());
            }
            return rows;
        }
    }

    private void EnsureGraph(NativeApi api, PathGraph graph, CancellationToken cancellationToken)
    {
        if (ReferenceEquals(_graph, graph)) return;
        GraphValidation.Validate(graph);
        var offsets = new int[checked(graph.Nodes.Length + 1)];
        for (var node = 0; node < graph.Nodes.Length; node++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            offsets[node + 1] = checked(offsets[node] + graph.Edges[node].Length);
        }
        var destinations = new int[offsets[^1]];
        var costs = new long[offsets[^1]];
        for (var node = 0; node < graph.Nodes.Length; node++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var offset = offsets[node];
            foreach (var edge in graph.Edges[node])
            {
                destinations[offset] = edge.To;
                costs[offset++] = edge.Cost;
            }
        }

        // Release the previous upload before allocating a new graph, so a graph
        // replacement does not temporarily require twice the device memory.
        if (_context != IntPtr.Zero) api.Destroy(_context);
        _context = IntPtr.Zero;
        _graph = null;
        cancellationToken.ThrowIfCancellationRequested();
        api.Check(api.CreateGraph(graph.Nodes.Length, destinations.Length, offsets,
            destinations, costs, _deviceOrdinal, out _context));
        _graph = graph;
    }

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    ~CudaPathSolver() => Release();

    private void Release()
    {
        lock (_gate)
        {
            var api = _api;
            if (api is null) return;
            if (_context != IntPtr.Zero) api.Destroy(_context);
            _context = IntPtr.Zero;
            _graph = null;
            _api = null;
            api.Dispose();
        }
    }

    private static string Decode(byte[] value)
    {
        var length = Array.IndexOf(value, (byte)0);
        return Encoding.UTF8.GetString(value, 0, length < 0 ? value.Length : length);
    }

    private sealed class NativeApi : IDisposable
    {
        private IntPtr _library;
        internal readonly DeviceNameCall DeviceName;
        internal readonly LastErrorCall LastError;
        internal readonly CreateGraphCall CreateGraph;
        internal readonly BeginSourceCall BeginSource;
        internal readonly BeginSourcesCall BeginSources;
        internal readonly StepCall Step;
        internal readonly CopyResultCall CopyResult;
        internal readonly CopyBatchResultCall CopyBatchResult;
        internal readonly DestroyCall Destroy;

        internal NativeApi(string path)
        {
            _library = NativeLibrary.Load(path);
            try
            {
                DeviceName = Get<DeviceNameCall>("am_cuda_device_name");
                LastError = Get<LastErrorCall>("am_cuda_last_error");
                CreateGraph = Get<CreateGraphCall>("am_cuda_create_graph");
                BeginSource = Get<BeginSourceCall>("am_cuda_begin_source");
                BeginSources = Get<BeginSourcesCall>("am_cuda_begin_sources");
                Step = Get<StepCall>("am_cuda_step");
                CopyResult = Get<CopyResultCall>("am_cuda_copy_result");
                CopyBatchResult = Get<CopyBatchResultCall>("am_cuda_copy_batch_result");
                Destroy = Get<DestroyCall>("am_cuda_destroy");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private T Get<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

        internal void Check(int status)
        {
            if (status == 0) return;
            var buffer = new byte[4096];
            LastError(buffer, buffer.Length);
            var detail = Decode(buffer);
            var message = $"CUDA 错误 {status}：{detail}";
            if (status == 3) throw new OverflowException(message);
            throw new InvalidOperationException(message);
        }

        public void Dispose()
        {
            if (_library == IntPtr.Zero) return;
            NativeLibrary.Free(_library);
            _library = IntPtr.Zero;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int DeviceNameCall(int deviceOrdinal, [Out] byte[] output, int capacity);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int LastErrorCall([Out] byte[] output, int capacity);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int CreateGraphCall(int nodeCount, int edgeCount, [In] int[] offsets,
            [In] int[] destinations, [In] long[] costs, int deviceOrdinal, out IntPtr context);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int BeginSourceCall(IntPtr context, int source);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int BeginSourcesCall(IntPtr context, [In] int[] sources, int sourceCount);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int StepCall(IntPtr context, int maximumRounds, out int completed);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int CopyResultCall(IntPtr context, [Out] long[] distances, [Out] int[] predecessors);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int CopyBatchResultCall(IntPtr context, [Out] long[] distances, [Out] int[] predecessors, int elementCount);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void DestroyCall(IntPtr context);
    }
}
