namespace Technopro.Othello.Tests.Helpers;

using System.Collections.Concurrent;

/// <summary>
/// Post された継続を即時実行せず保持する SynchronizationContext。
/// 「待機は完了したが、継続はまだ実行されていない」状態をテストで作るために使う。
/// </summary>
public sealed class QueuedSynchronizationContext : SynchronizationContext
{
	private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

	/// <summary>保留されている継続の数。</summary>
	public int PendingCount => _queue.Count;

	/// <summary>継続を実行せずに保留する。</summary>
	public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

	/// <summary>保留されている継続を呼び出しスレッドで順に実行する。</summary>
	public void RunPending()
	{
		while (_queue.TryDequeue(out var item))
			item.Callback(item.State);
	}
}
