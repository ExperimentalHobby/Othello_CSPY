namespace Technopro.Othello.ViewModels;

/// <summary>
/// 1 秒ごとにカウントダウンするタイマー（Issue #127: GameViewModel からのタイマー機能分離）。
/// UI・ゲーム状態に依存しない自己完結したロジックとし、<see cref="Tick"/> / <see cref="Expired"/>
/// イベントで呼び出し元（GameViewModel）に通知する。
/// 停止と通知は同じロックで直列化するため、<see cref="Stop"/> から戻った後に停止済みのタイマーが
/// 通知することはない。ハンドラはロックを保持したまま呼ばれるので、
/// ハンドラ内で別スレッドの <see cref="Stop"/> 完了を同期的に待たないこと（デッドロックする）。
/// </summary>
public class TurnTimerService : IDisposable
{
	private readonly Lock _gate = new();
	private CancellationTokenSource? _cts;

	/// <summary>
	/// 残り秒数が変化するたびに発火する（Start 直後・毎秒のデクリメント・Stop 時の 0 リセット）。
	/// </summary>
	public event Action<int>? Tick;

	/// <summary>
	/// カウントダウンが Stop でキャンセルされず、自然に残り 0 秒へ到達した（時間切れ）ときに発火する。
	/// </summary>
	public event Action? Expired;

	/// <summary>
	/// durationSeconds 秒からカウントダウンを開始する。
	/// 既に実行中のタイマーがあれば、まず <see cref="Stop"/> と同じ手順で停止してから開始する。
	/// </summary>
	/// <param name="durationSeconds">カウントダウンする秒数</param>
	public void Start(int durationSeconds)
	{
		lock (_gate)
		{
			Stop();

			var cts = new CancellationTokenSource();
			_cts = cts;
			_ = RunAsync(durationSeconds, cts.Token);
		}
	}

	/// <summary>
	/// タイマーを停止し、残り秒数を 0 として Tick を発火する。
	/// 実行中のタイマーがなくても安全に呼び出せる。
	/// </summary>
	public void Stop()
	{
		lock (_gate)
		{
			_cts?.Cancel();
			_cts?.Dispose();
			_cts = null;
			Tick?.Invoke(0);
		}
	}

	/// <summary>
	/// カウントダウン本体。1 秒ごとに Tick を発火し、キャンセルされずに 0 秒へ到達したら Expired を発火する。
	/// </summary>
	private async Task RunAsync(int durationSeconds, CancellationToken ct)
	{
		int remaining = durationSeconds;
		Tick?.Invoke(remaining);

		try
		{
			while (remaining > 0)
			{
				await Task.Delay(1000, ct);
				// 待機完了後、再開するまでの間に Stop された場合は例外が出ないため、ここで確認する
				lock (_gate)
				{
					if (ct.IsCancellationRequested) return;
					remaining--;
					Tick?.Invoke(remaining);
				}
			}
		}
		catch (OperationCanceledException)
		{
			return;
		}

		// 直前の Tick のハンドラや別スレッドで Stop された場合は通知しない
		lock (_gate)
		{
			if (!ct.IsCancellationRequested)
				Expired?.Invoke();
		}
	}

	/// <summary>保持している CancellationTokenSource を破棄する。</summary>
	public void Dispose()
	{
		lock (_gate)
		{
			_cts?.Cancel();
			_cts?.Dispose();
			_cts = null;
		}
		GC.SuppressFinalize(this);
	}
}
