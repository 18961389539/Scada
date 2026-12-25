using System.Runtime.CompilerServices;

namespace Scada.Engine.History;

/// <summary>
/// 多路有序历史流归并：输入流各自按 (TagId,Ts) 升序，输出全局升序并在重复键上保留编号最小的源（在线优先）。
/// 只在内存中保留每个源的一行头，不把整段历史装入内存；提前退出时释放全部底层读取器。
/// </summary>
internal static class HistoryStreamMerger
{
    public static async IAsyncEnumerable<T> MergeAsync<T>(IReadOnlyList<IAsyncEnumerable<T>> sources,
        Func<T, (int TagId, long Ts)> keySelector, [EnumeratorCancellation] CancellationToken ct)
    {
        if (sources.Count == 0) yield break;
        var enumerators = new List<IAsyncEnumerator<T>>(sources.Count);
        var queue = new PriorityQueue<int, (int TagId, long Ts, int Source)>();
        try
        {
            for (var index = 0; index < sources.Count; index++)
            {
                var enumerator = sources[index].GetAsyncEnumerator(ct);
                enumerators.Add(enumerator);
                if (await enumerator.MoveNextAsync())
                {
                    var (tagId, ts) = keySelector(enumerator.Current);
                    queue.Enqueue(index, (tagId, ts, index));
                }
            }
            (int TagId, long Ts)? last = null;
            while (queue.TryDequeue(out var sourceIndex, out var priority))
            {
                ct.ThrowIfCancellationRequested();
                var current = enumerators[sourceIndex].Current;
                var key = (priority.TagId, priority.Ts);
                if (await enumerators[sourceIndex].MoveNextAsync())
                {
                    var (nextTag, nextTs) = keySelector(enumerators[sourceIndex].Current);
                    queue.Enqueue(sourceIndex, (nextTag, nextTs, sourceIndex));
                }
                if (last == key) continue; // 重复键：编号更小的源（在线优先）已输出
                last = key;
                yield return current;
            }
        }
        finally
        {
            foreach (var enumerator in enumerators)
            {
                try { await enumerator.DisposeAsync(); }
                catch (Exception) { /* 读取器释放失败不应掩盖查询结果/取消 */ }
            }
        }
    }
}
