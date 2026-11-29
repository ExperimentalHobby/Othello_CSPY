namespace Technopro.Othello.Tests.ViewModels;

using System.Collections.Concurrent;
using System.Diagnostics;
using Technopro.Othello.ViewModels;

/// <summary>
/// TurnTimerService の単体テスト（Issue #127: GameViewModel からのタイマー分離）。
/// UI・GameViewModel に依存しない純粋なカウントダウンタイマーとしての挙動を検証する。
/// </summary>
public class TurnTimerServiceTests
{
	/// <summary>
	/// 条件が真になるまでポーリングして待つ（固定 Task.Delay と異なり、CI 環境の負荷で
	/// 実際の所要時間が伸びても、上限内であればフレーキーにならない。Issue #128 で発生した
	/// Linux ランナーでのタイミング起因の失敗を受けて導入）。
	/// </summary>
	/// <param name="condition">真になるまで待つ条件</param>
	/// <param name="timeoutMs">この時間内に条件が真にならなければ諦めて抜ける（呼び出し元の Assert で失敗として検出される）</param>
	private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
	{
		var sw = Stopwatch.StartNew();
		while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
			await Task.Delay(20);
	}

	/// <summary>
	/// Start 呼び出し直後（最初の await 前）に、指定した秒数で Tick が同期的に発火することを確認する。
	/// パス条件: Start(5) 呼び出し直後に tick 引数が 5 であること。
	/// </summary>
	[Fact]
	public void Start_FiresTickImmediatelyWithDuration()
	{
		var timer = new TurnTimerService();
		int? received = null;
		timer.Tick += remaining => received = remaining;

		timer.Start(5);

		Assert.Equal(5, received);
	}

	/// <summary>
	/// 1 秒経過ごとに Tick がデクリメントして発火することを確認する。
	/// 固定時間の待機ではなく条件成立をポーリングすることで、CI 環境の負荷で
	/// 実時間が伸びてもフレーキーにならないようにする。
	/// パス条件: Start(2) 後、最新 Tick 値が 1 になること。
	/// </summary>
	[Fact]
	public async Task Start_TicksDownEverySecond()
	{
		var timer = new TurnTimerService();
		int? received = null;
		timer.Tick += remaining => received = remaining;

		timer.Start(2);
		await WaitUntilAsync(() => received == 1);

		Assert.Equal(1, received);
	}

	/// <summary>
	/// 残り時間が 0 に到達すると Expired が発火することを確認する。
	/// 固定時間の待機ではなく条件成立をポーリングすることで、CI 環境の負荷で
	/// 実時間が伸びてもフレーキーにならないようにする。
	/// パス条件: Start(1) 後、Expired が発火すること。
	/// </summary>
	[Fact]
	public async Task Start_WhenDurationElapses_FiresExpired()
	{
		var timer = new TurnTimerService();
		bool expired = false;
		timer.Expired += () => expired = true;

		timer.Start(1);
		await WaitUntilAsync(() => expired);

		Assert.True(expired);
	}

	/// <summary>
	/// Stop を呼ぶと即座に Tick(0) が発火し、以降は Expired が発火しないことを確認する。
	/// パス条件: Stop 直後の tick が 0 であり、待機後も Expired が発火していないこと。
	/// </summary>
	[Fact]
	public async Task Stop_FiresTickZero_AndPreventsExpired()
	{
		var timer = new TurnTimerService();
		int? received = null;
		bool expired = false;
		timer.Tick += remaining => received = remaining;
		timer.Expired += () => expired = true;

		timer.Start(5);
		timer.Stop();
		Assert.Equal(0, received);

		// 「発火しないこと」の確認のため、Expired 未発火を待ち続けるポーリングは使えない。
		// Start(5) に対して十分短い（1/5 未満の）固定待機で「発火していないこと」を確認する。
		await Task.Delay(1000);

		Assert.False(expired);
	}

	/// <summary>
	/// Post された継続を即時実行せず保持する SynchronizationContext。
	/// 「待機は完了したが、継続はまだ実行されていない」状態をテストで作るために使う。
	/// </summary>
	private sealed class QueuedSynchronizationContext : SynchronizationContext
	{
		private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

		public bool HasPending => !_queue.IsEmpty;

		public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

		public void RunPending()
		{
			while (_queue.TryDequeue(out var item))
				item.Callback(item.State);
		}
	}

	/// <summary>
	/// 待機完了後、継続が実行される前に Stop した場合、古いタイマーが通知しないことを確認する（Issue #260）。
	/// パス条件: Stop の Tick(0) より後に Tick が発火せず、Expired も発火しないこと。
	/// </summary>
	[Fact]
	public void Stop_AfterDelayCompletedBeforeContinuation_DoesNotNotify()
	{
		var context = new QueuedSynchronizationContext();
		var original = SynchronizationContext.Current;
		var timer = new TurnTimerService();
		var ticks = new List<int>();
		bool expired = false;
		timer.Tick += ticks.Add;
		timer.Expired += () => expired = true;

		try
		{
			SynchronizationContext.SetSynchronizationContext(context);
			timer.Start(1);
			Assert.True(SpinWait.SpinUntil(() => context.HasPending, 5000), "待機が完了しませんでした");

			timer.Stop();
			context.RunPending();
		}
		finally
		{
			SynchronizationContext.SetSynchronizationContext(original);
		}

		// 先頭の 0 は Start 内部の Stop によるもの
		Assert.Equal(new[] { 0, 1, 0 }, ticks);
		Assert.False(expired);
	}

	/// <summary>
	/// 残り 0 秒の Tick ハンドラ内で Stop した場合、時間切れを通知しないことを確認する（PR #287 レビュー）。
	/// パス条件: Expired が発火しないこと。
	/// </summary>
	[Fact]
	public async Task Stop_InsideFinalTickHandler_DoesNotFireExpired()
	{
		using var timer = new TurnTimerService();
		bool countingDown = false;
		bool stoppedInHandler = false;
		bool expired = false;
		timer.Expired += () => expired = true;
		timer.Tick += remaining =>
		{
			// Start 内部の Stop も Tick(0) を出すため、カウント開始後の 0 だけを対象にする
			if (remaining == 1) countingDown = true;
			if (remaining != 0 || !countingDown) return;
			countingDown = false;
			timer.Stop();
			stoppedInHandler = true;
		};

		timer.Start(1);
		await WaitUntilAsync(() => stoppedInHandler);
		// Expired は Tick の直後に呼ばれるため、「発火しないこと」の確認には少し待つ
		await Task.Delay(100);

		Assert.True(stoppedInHandler);
		Assert.False(expired);
	}

	/// <summary>
	/// 通知の実行中に別スレッドから Stop した場合、Stop は通知の完了を待ち、
	/// 戻った後は古いタイマーが通知しないことを確認する（PR #287 レビュー）。
	/// パス条件: ハンドラ実行中は Stop が完了せず、完了後に Tick も Expired も増えないこと。
	/// </summary>
	[Fact]
	public async Task Stop_FromAnotherThreadDuringNotification_WaitsAndSilencesTimer()
	{
		using var timer = new TurnTimerService();
		using var handlerEntered = new ManualResetEventSlim();
		using var releaseHandler = new ManualResetEventSlim();
		bool countingDown = false;
		int notifications = 0;
		timer.Expired += () => Interlocked.Increment(ref notifications);
		timer.Tick += remaining =>
		{
			Interlocked.Increment(ref notifications);
			if (remaining == 1) countingDown = true;
			if (remaining != 0 || !countingDown) return;
			countingDown = false;
			handlerEntered.Set();
			releaseHandler.Wait(TimeSpan.FromSeconds(5));
		};

		timer.Start(1);
		Assert.True(await Task.Run(() => handlerEntered.Wait(TimeSpan.FromSeconds(5))), "最後の Tick が来ませんでした");

		var stopping = Task.Run(timer.Stop);
		// 「完了しないこと」の確認のため、固定時間だけ待つ
		bool completedDuringHandler = await Task.WhenAny(stopping, Task.Delay(200)) == stopping;
		releaseHandler.Set();
		await stopping;
		int notificationsAfterStop = Volatile.Read(ref notifications);
		await Task.Delay(100);

		Assert.False(completedDuringHandler);
		Assert.Equal(notificationsAfterStop, Volatile.Read(ref notifications));
	}

	/// <summary>
	/// Start を連続で呼ぶと、先に開始したタイマーはキャンセルされ Expired を発火しないことを確認する。
	/// パス条件: Start(1) 直後に Start(5) を呼び、Expired が発火していないこと。
	/// </summary>
	[Fact]
	public async Task Start_CalledAgain_CancelsPreviousTimer()
	{
		var timer = new TurnTimerService();
		bool expired = false;
		timer.Expired += () => expired = true;

		timer.Start(1);
		timer.Start(5);

		// 「発火しないこと」の確認のため、Expired 未発火を待ち続けるポーリングは使えない。
		// 2 回目の Start(5) に対して十分短い固定待機で「発火していないこと」を確認する。
		await Task.Delay(1000);

		Assert.False(expired);
	}
}
