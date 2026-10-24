"""Read-only native CUDA verification using only Python's standard library.

Run after Build-Cuda.ps1. This generates synthetic graphs in memory; it never
opens map exports or database files. The optional argument is the DLL path.
"""
import ctypes as c
import random
import sys
from pathlib import Path


INF = (1 << 63) - 1
INT = c.c_int
LONG = c.c_int64
INTP = c.POINTER(INT)
LONGP = c.POINTER(LONG)
VOID = c.c_void_p
library = c.CDLL(str(Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else
                     Path(__file__).resolve().parent / "bin" / "ArgumentMapPathCore.dll"))


def bind(name, arguments, result=INT):
    function = getattr(library, name)
    function.argtypes = arguments
    function.restype = result
    return function


device_name = bind("am_cuda_device_name", [INT, c.c_char_p, INT])
last_error = bind("am_cuda_last_error", [c.c_char_p, INT])
create = bind("am_cuda_create_graph", [INT, INT, INTP, INTP, LONGP, INT, c.POINTER(VOID)])
begin = bind("am_cuda_begin_source", [VOID, INT])
step = bind("am_cuda_step", [VOID, INT, INTP])
copy = bind("am_cuda_copy_result", [VOID, LONGP, INTP])
destroy = bind("am_cuda_destroy", [VOID], None)


def check(status):
    if status:
        error = c.create_string_buffer(4096)
        last_error(error, len(error))
        raise RuntimeError(f"CUDA status {status}: {error.value.decode('utf-8')}")


def reference(graph, source):
    # Independent bounded-hop dynamic programming with unbounded Python integers.
    # After round k, distances cover all walks of at most k edges. A shortest
    # route in a nonnegative graph needs at most node_count - 1 edges.
    distances = [None] * len(graph)
    predecessors = [-1] * len(graph)
    distances[source] = 0
    predecessors[source] = -2
    for _ in range(len(graph) - 1):
        following = distances.copy()
        changed = False
        for node, edges in enumerate(graph):
            if distances[node] is None:
                continue
            for target, cost in edges:
                proposed = distances[node] + cost
                if following[target] is None or proposed < following[target]:
                    following[target] = proposed
                    predecessors[target] = node
                    changed = True
        distances = following
        if not changed:
            break
    if any(distance is not None and distance >= INF for distance in distances):
        raise OverflowError("A reachable shortest distance reserves Int64.MaxValue for infinity")
    return [INF if distance is None else distance for distance in distances], predecessors


def upload(graph):
    offsets = [0]
    targets, costs = [], []
    for edges in graph:
        targets.extend(target for target, _ in edges)
        costs.extend(cost for _, cost in edges)
        offsets.append(len(targets))
    context = VOID()
    check(create(len(graph), len(targets), (INT * len(offsets))(*offsets),
                 (INT * len(targets))(*targets), (LONG * len(costs))(*costs), 0,
                 c.byref(context)))
    return context


def gpu(context, count, source, batch=128):
    check(begin(context, source))
    finished = INT()
    for _ in range(count + 2):
        check(step(context, batch, c.byref(finished)))
        if finished.value:
            distances, predecessors = (LONG * count)(), (INT * count)()
            check(copy(context, distances, predecessors))
            return list(distances), list(predecessors)
    raise AssertionError("CUDA failed to complete a bounded source row")


rows_checked = 0


def verify(graph, sources=None, batch=128):
    global rows_checked
    context = upload(graph)
    try:
        for source in range(len(graph)) if sources is None else sources:
            expected = reference(graph, source)
            actual = gpu(context, len(graph), source, batch)
            # The independent edge-round oracle can choose another equal-cost
            # predecessor than simultaneous legacy propagation. Compare distances,
            # then prove every actual predecessor chain is a real optimal route.
            assert actual[0] == expected[0], ("CPU/CUDA distance mismatch", source, expected, actual, graph)
            distances, predecessors = actual
            for target, distance in enumerate(distances):
                if distance == INF:
                    assert predecessors[target] == -1
                    continue
                visited = set()
                node = target
                path_cost = 0
                while node != source:
                    assert node not in visited, "Predecessor cycle"
                    visited.add(node)
                    parent = predecessors[node]
                    assert 0 <= parent < len(graph), "Invalid reachable predecessor"
                    edge_costs = [cost for destination, cost in graph[parent] if destination == node]
                    assert edge_costs, "Predecessor uses a missing/forbidden edge"
                    path_cost += min(edge_costs)
                    node = parent
                assert predecessors[source] == -2
                assert path_cost == distance, "Predecessor route is not shortest"
            rows_checked += 1
    finally:
        destroy(context)


name = c.create_string_buffer(512)
check(device_name(0, name, len(name)))
print("Device:", name.value.decode("utf-8"), flush=True)

# Isolated nodes, directed reachability, zero-cost cycles, equal-path ties,
# duplicate arcs, 64-bit distances, and the largest representable finite value.
verify([[]])
verify([[], [], []])
verify([[(1, 1)], [(2, 2)], [], []])
verify([[(1, 0), (2, 0)], [(2, 0), (3, 1)], [(0, 0), (3, 1)], []], batch=1)
verify([[(1, 10), (1, 2), (1, 5)], [(2, 0)], []])
verify([[(1, 1 << 40)], [(2, 1 << 40)], []])
verify([[(1, INF - 1)], [(2, 0)], []])
# Non-optimal overflowing walks must not invalidate a finite shortest path,
# whether its valid predecessor is already known or discovered later.
verify([[(1, INF - 2), (2, INF - 1)], [(2, 2)], []], batch=1)
verify([[(1, INF - 4), (2, INF - 3)], [(3, 5)], [(3, 1)], []], batch=1)
verify([[(node + 1, 0)] if node < 1024 else [] for node in range(1025)],
       sources=[0, 256, 1024], batch=37)

randomizer = random.Random(20261030)
for case in range(160):
    count = randomizer.randint(1, 42)
    graph = [[] for _ in range(count)]
    for node in range(count):
        for target in range(count):
            if randomizer.random() < 0.16:
                graph[node].append((target, randomizer.choice([0, 0, 1, 2, 17, 1 << 34])))
        randomizer.shuffle(graph[node])
    verify(graph, batch=(1 if case % 17 == 0 else 128))

for cost in (1, 2):
    overflow_graph = [[(1, INF - 1)], [(2, cost)], []]
    try:
        reference(overflow_graph, 0)
        raise AssertionError("Unbounded oracle must confirm an unrepresentable shortest path")
    except OverflowError:
        pass
    context = upload(overflow_graph)
    try:
        check(begin(context, 0))
        finished = INT()
        assert step(context, 128, c.byref(finished)) == 3, "Overflow must be explicit"
        assert copy(context, (LONG * 3)(), (INT * 3)()) == 1, "Failed row must not be readable"
        # A failed row must not poison the next source.
        assert gpu(context, 3, 2) == reference([[(1, INF - 1)], [(2, cost)], []], 2)
    finally:
        destroy(context)

# Restart an unfinished source: this is what happens after managed cancellation.
graph = [[(i + 1, 1)] if i < 299 else [] for i in range(300)]
context = upload(graph)
try:
    check(begin(context, 0))
    finished = INT()
    check(step(context, 1, c.byref(finished)))
    assert not finished.value
    assert copy(context, (LONG * 300)(), (INT * 300)()) == 1
    assert gpu(context, 300, 150) == reference(graph, 150)
finally:
    destroy(context)

invalid = VOID()
assert create(1, 1, (INT * 2)(0, 1), (INT * 1)(2), (LONG * 1)(0), 0, c.byref(invalid)) == 1
assert not invalid.value
assert create(1, 1, (INT * 2)(0, 1), (INT * 1)(0), (LONG * 1)(-1), 0, c.byref(invalid)) == 1
assert create(1, 1, (INT * 2)(0, 1), (INT * 1)(0), (LONG * 1)(INF), 0, c.byref(invalid)) == 1
assert create(0, 0, (INT * 1)(0), None, None, 0, c.byref(invalid)) == 1
assert begin(None, 0) == 1
assert device_name(999999, name, len(name)) == 2
print(f"PASS: {rows_checked} source rows with exact independent distances and valid shortest predecessor paths; overflow, invalid input, restart, and cycle checks.")
