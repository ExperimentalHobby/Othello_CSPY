namespace Technopro.Othello.Tests.ViewModels;

using Technopro.Othello.Core.AI;
using Technopro.Othello.Core.Kifu;
using Technopro.Othello.Core.Models;
using Technopro.Othello.Core.Rules;
using Technopro.Othello.Tests.Helpers;
using Technopro.Othello.Core.Settings;
using Technopro.Othello.ViewModels;

/// <summary>
/// GameViewModel の結合テスト。
/// 実 Python AI の代わりにモック AI を注入し、AI 連携・設定変更・キャンセルの挙動を検証する。
/// </summary>
public class GameViewModelTests
{
	/// <summary>
	/// 盤面から常に最初の有効手を返す決定的なモック AI。
	/// GetBestMove 呼び出し時に onMove コールバックを発火する（AI が着手したことの検出に使う）。
	/// </summary>
	private sealed class FakeAI : IAIStrategy
	{
		private readonly Action? _onMove;
		public DifficultyLevel Difficulty { get; }
		public string EngineName => "AI: Fake";

		public FakeAI(DifficultyLevel difficulty, Action? onMove = null)
		{
			Difficulty = difficulty;
			_onMove = onMove;
		}

		public Position GetBestMove(Board board, PlayerColor playerColor)
		{
			var move = OthelloRules.GetValidMoves(board, playerColor)[0];
			_onMove?.Invoke();
			return move;
		}
	}

	/// <summary>
	/// GetBestMove が解放されるまでブロックし、Dispose されると例外を投げるモック AI。
	/// 「AI 思考中に新規ゲーム」の競合（プロセス強制終了に相当）を再現するために使う。
	/// </summary>
	private sealed class BlockingFakeAI : IAIStrategy, IDisposable
	{
		private readonly ManualResetEventSlim _entered;
		private readonly ManualResetEventSlim _gate = new(false);
		private volatile bool _disposed;
		public DifficultyLevel Difficulty { get; }
		public string EngineName => "AI: Fake";

		public BlockingFakeAI(DifficultyLevel difficulty, ManualResetEventSlim entered)
		{
			Difficulty = difficulty;
			_entered = entered;
		}

		public Position GetBestMove(Board board, PlayerColor playerColor)
		{
			_entered.Set();   // 思考開始を通知
			_gate.Wait();     // 解放 or Dispose まで待機
			if (_disposed)
				throw new InvalidOperationException("AI disposed (プロセス強制終了に相当)");
			return OthelloRules.GetValidMoves(board, playerColor)[0];
		}

		public void Dispose()
		{
			_disposed = true;
			_gate.Set();
		}
	}

	private static readonly TimeSpan Timeout = TestWait.DefaultTimeout;

	/// <summary>
	/// 盤面の石の総数が指定数になり、かつ AI の思考中フラグが下りるまで待つ。
	/// 「AI の GetBestMove が呼ばれた」だけでは ProcessAIMoveAsync 内の MakeMove 反映が完了している保証がないため、
	/// 反映後の石数（初期 4 + 着手ごとに 1）を完了シグナルとして使う。
	/// ただし ProcessAIMoveAsync はスコア更新後の finally で IsAIThinking = false にするため、石数だけでは
	/// 次の操作を受け付けられる状態まで待てない。IsAIThinking が true のまま次の SquareClicked を実行すると
	/// ガードで無視されてしまうので、<c>!IsAIThinking</c> も待機条件に含める。
	/// </summary>
	private static void WaitForPieceCount(GameViewModel vm, int total)
		=> TestWait.Until(
			() => vm.BlackScore + vm.WhiteScore == total && !vm.IsAIThinking,
			$"盤面の石数が {total} になり、かつ IsAIThinking が false になる状態になりませんでした");

	/// <summary>
	/// 注入した AI ファクトリで構築すると、盤面 64 マス・初期スコア 2/2・進行中状態になることを確認する。
	/// パス条件: BoardSquares が 64、BlackScore/WhiteScore が 2、IsGameInProgress が true、ファクトリ呼び出しが 1 回であること。
	/// </summary>
	[Fact]
	public void Constructor_WithInjectedFactory_InitializesGame()
	{
		int created = 0;
		using var vm = new GameViewModel(d => { created++; return new FakeAI(d); });

		Assert.True(vm.IsGameInProgress);
		Assert.Equal(64, vm.BoardSquares.Count);
		Assert.Equal(2, vm.BlackScore);
		Assert.Equal(2, vm.WhiteScore);
		Assert.Equal(1, created); // 人間=黒（先手）なので AI は初手を打たず、ファクトリ生成は 1 回のみ
	}

	/// <summary>
	/// DifficultyIndex / HumanColorIndex が DifficultyLevel / PlayerColor と正しく相互変換されることを確認する。
	/// パス条件: 各 index 設定後に対応する列挙値が得られ、getter も一致すること。
	/// </summary>
	[Fact]
	public void IndexProperties_MapToEnums()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));

		// Beginner=0, Easy=1, Normal=2, Hard=3, Expert=4
		vm.DifficultyIndex = 0;
		Assert.Equal(DifficultyLevel.Beginner, vm.Difficulty);
		vm.DifficultyIndex = 1;
		Assert.Equal(DifficultyLevel.Easy, vm.Difficulty);
		vm.DifficultyIndex = 3;
		Assert.Equal(DifficultyLevel.Hard, vm.Difficulty);
		Assert.Equal(3, vm.DifficultyIndex);
		vm.DifficultyIndex = 4;
		Assert.Equal(DifficultyLevel.Expert, vm.Difficulty);
		Assert.Equal(4, vm.DifficultyIndex);

		vm.HumanColorIndex = 0;
		Assert.Equal(PlayerColor.Black, vm.HumanColor);
		Assert.Equal(0, vm.HumanColorIndex);
	}

	/// <summary>
	/// 初手前に難易度を変更すると、新しい難易度で AI を作り直してゲームが再起動することを確認する（#3）。
	/// パス条件: 難易度変更後にファクトリが再度呼ばれ、生成された AI の Difficulty が新しい値であること。
	/// 注: RestartIfConfiguringBeforeFirstMove() は StartNewGameAsync()（非同期）を使うため、
	///     ファクトリ呼び出し完了まで待機してから検証する。
	/// </summary>
	[Fact]
	public void ChangingDifficulty_BeforeFirstMove_RestartsWithNewDifficulty()
	{
		int created = 0;
		FakeAI? last = null;
		using var vm = new GameViewModel(d => { created++; last = new FakeAI(d); return last; });

		Assert.Equal(1, created);

		vm.DifficultyIndex = 3; // Hard へ変更（index 3 = Hard）→ 初期状態なので非同期再起動

		// 非同期再起動の完了を待機（FakeAI の生成は瞬時なので短時間で確認できる）
		TestWait.Until(() => Volatile.Read(ref created) == 2, "難易度変更後に AI ファクトリが再度呼ばれませんでした");
		Assert.Equal(DifficultyLevel.Hard, last!.Difficulty); // 新しい難易度が反映されている
		Assert.True(vm.IsGameInProgress);
	}

	/// <summary>
	/// 初手前に色を白へ変更すると再起動し、AI（黒）が先手として実際に着手することを確認する（#3 ソフトロック回帰）。
	/// パス条件: 色変更後、AI の GetBestMove が呼ばれること（手番不整合で固まらない）。
	/// </summary>
	[Fact]
	public void ChangingColorToWhite_BeforeFirstMove_LetsAiTakeFirstTurn()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		vm.HumanColorIndex = 1; // 白に変更 → 再起動 → AI（黒）が先手

		Assert.True(aiMoved.Wait(Timeout)); // AI が手番を取れた（ソフトロックしない）
		Assert.True(vm.IsGameInProgress);
	}

	/// <summary>
	/// 人間が着手すると AI が応答着手することを確認する（注入 AI 経由の通常フロー）。
	/// パス条件: 人間の着手後に AI の GetBestMove が呼ばれ、ゲームが進行中のままであること。
	/// </summary>
	[Fact]
	public void HumanMove_TriggersAiResponse()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		// 人間=黒の初期有効手のひとつに着手する
		vm.SquareClickedCommand.Execute(new Position(2, 3));

		Assert.True(aiMoved.Wait(Timeout)); // AI（白）が応答した
		Assert.True(vm.IsGameInProgress);
	}

	/// <summary>
	/// ProcessAIMoveAsync が AI（バックグラウンドスレッド上で動く GetBestMove）に渡す盤面が、
	/// _engine.CurrentBoard の可変な参照そのものではなく Clone された独立コピーであることを確認する
	/// （Issue #166）。GameEngine.MakeMove は盤面オブジェクトを in-place で書き換えるため、
	/// 生の参照を渡すと、AI が着手を計算している間に別スレッドから盤面が書き換わる競合リスクがある。
	/// パス条件: AI が受け取った Board インスタンスが、対局終了後の _engine.CurrentBoard と
	/// 異なるオブジェクト参照であること（Clone されていれば、AI の着手適用後に同一参照に
	/// なることはない）。
	/// </summary>
	[Fact]
	public void ProcessAIMoveAsync_PassesClonedBoard_NotLiveEngineReference()
	{
		BoardCapturingFakeAI? capturingAi = null;
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d =>
		{
			capturingAi = new BoardCapturingFakeAI(d, aiMoved);
			return capturingAi;
		});

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(aiMoved.Wait(Timeout));
		WaitForPieceCount(vm, 6); // ProcessAIMoveAsync 内の MakeMove 完了を待つ

		Assert.NotNull(capturingAi!.ReceivedBoard);
		Assert.NotSame(vm.EngineCurrentBoard, capturingAi.ReceivedBoard);
	}

	/// <summary>
	/// AI 思考中に新規ゲームを開始しても、古いタスクの例外が新しいゲームを壊さないことを確認する（#2 回帰）。
	/// パス条件: 古い AI の強制終了後も IsGameInProgress が true のままであること。
	/// </summary>
	[Fact]
	public void StartingNewGame_WhileAiThinking_DoesNotBreakNewGame()
	{
		using var entered = new ManualResetEventSlim(false);
		var f = (DifficultyLevel d) => (IAIStrategy)new BlockingFakeAI(d, entered);
		using var vm = new GameViewModel(f);

		// 色を白に変更 → 再起動 → AI（黒）が先手で思考開始しブロックする
		vm.HumanColorIndex = 1;
		Assert.True(entered.Wait(Timeout)); // AI が GetBestMove 内で思考中（ブロック中）

		// 思考中に新規ゲーム開始（旧 cts をキャンセルし旧 AI を Dispose → GetBestMove が例外送出）
		vm.StartNewGame();

		// 旧タスクの catch が走る猶予を与える（修正前はここで IsGameInProgress=false にしていた）。
		// 「何も起きないこと」の検証で観測できる完了シグナルが無いため、意図的に固定時間待ちとしている（Issue #222）
		Thread.Sleep(500);

		Assert.True(vm.IsGameInProgress); // 新しいゲームは壊れていない
	}

	// ========== #3: Undo ==========

	/// <summary>
	/// 人間が 1 手打った後に Undo すると初期スコア（2/2）に戻ることを確認する。
	/// BlockingFakeAI で AI をブロックしておくことでエンジン状態への競合を防ぐ。
	/// パス条件: Undo 後に BlackScore=2、WhiteScore=2 になること。
	/// </summary>
	[Fact]
	public void Undo_AfterHumanMove_RestoresInitialScore()
	{
		using var entered = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new BlockingFakeAI(d, entered));

		// 人間（黒）が着手 → AI（白）が GetBestMove に入ってブロックする
		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(entered.Wait(Timeout));

		// AI がブロック中に Undo を呼ぶ（RelayCommand.Execute は CanExecute を無視して直接 OnUndo を呼ぶ）
		vm.UndoCommand.Execute(null);

		Assert.Equal(2, vm.BlackScore);
		Assert.Equal(2, vm.WhiteScore);
	}

	/// <summary>
	/// AI が着手した後に Undo すると、AI と人間の 2 手分がまとめて取り消されて初期スコアに戻ることを確認する
	/// （OnUndo の「AI ターンに戻った場合はさらに 1 回 Undo」動作の検証）。
	/// パス条件: Undo 後に BlackScore=2、WhiteScore=2 になること。
	/// </summary>
	[Fact]
	public void Undo_AfterAiResponds_UndoesBothMovesAndRestoresInitialScore()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		// 人間（黒）が着手 → AI（白）が応答
		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(aiMoved.Wait(Timeout));

		// AI の GetBestMove 後にエンジンへの MakeMove が非同期で完了するまで待機する
		// （ProcessAIMoveAsync 内で await Task.Run 完了 → _engine.MakeMove の順で実行される）
		WaitForPieceCount(vm, 6);

		vm.UndoCommand.Execute(null);

		Assert.Equal(2, vm.BlackScore);
		Assert.Equal(2, vm.WhiteScore);
	}

	// ========== #55: Undo 時の棋譜(_kifuMoves)巻き戻し ==========

	/// <summary>
	/// 人間が 1 手打った後に Undo すると、棋譜収集用リストからもその手が取り除かれることを確認する。
	/// パス条件: Undo 後に KifuMovesForTest が空であること。
	/// </summary>
	[Fact]
	public void Undo_AfterHumanMove_RemovesKifuMoveEntry()
	{
		using var entered = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new BlockingFakeAI(d, entered));

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(entered.Wait(Timeout));

		vm.UndoCommand.Execute(null);

		Assert.Empty(vm.KifuMovesForTest);
	}

	/// <summary>
	/// AI が応答着手した後に Undo すると、人間・AI 両方の手が棋譜収集用リストから取り除かれることを確認する。
	/// パス条件: Undo（2 回分）後に KifuMovesForTest が空であること。
	/// </summary>
	[Fact]
	public void Undo_AfterAiResponds_RemovesBothKifuMoveEntries()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(aiMoved.Wait(Timeout));

		WaitForPieceCount(vm, 6);

		vm.UndoCommand.Execute(null);

		Assert.Empty(vm.KifuMovesForTest);
	}

	/// <summary>
	/// 直後に相手が強制パスする局面で人間が着手し Undo すると、
	/// 本手とそれに付随するパス記録がまとめて正しく巻き戻ることを確認する（境界値: undoCount=1 で 2 件巻き戻し）。
	/// パス条件: Undo 後に KifuMovesForTest が空であること。
	/// </summary>
	[Fact]
	public void Undo_AcrossForcedPass_RemovesMoveAndPassEntryTogether()
	{
		// 全マス黒で埋め、(0,0)/(7,7) を空き、(0,1)/(7,6) を白にする。
		// 白は挟める石がなく有効手なし。黒が (0,0) に着手すると白は強制パスし、黒の手番のまま残る。
		var board = new Board();
		for (int r = 0; r < 8; r++)
			for (int c = 0; c < 8; c++)
				board.SetPiece(r, c, PlayerColor.Black);
		board.SetPiece(0, 0, PlayerColor.Empty);
		board.SetPiece(0, 1, PlayerColor.White);
		board.SetPiece(7, 7, PlayerColor.Empty);
		board.SetPiece(7, 6, PlayerColor.White);

		using var vm = new GameViewModel(d => new FakeAI(d));
		vm.LoadStateForTest(board, PlayerColor.Black); // 人間=黒（既定）

		vm.SquareClickedCommand.Execute(new Position(0, 0)); // 白は強制パス、黒の手番のまま
		Assert.Equal(2, vm.KifuMovesForTest.Count); // 本手 + パス記録

		vm.UndoCommand.Execute(null);

		Assert.Empty(vm.KifuMovesForTest);
	}

	/// <summary>
	/// AI 先手（人間=白）で AI の初手のみが打たれた状態から Undo すると、2 回目の
	/// _engine.Undo() が履歴不足で失敗するが、その場合でも実際に巻き戻った回数（1回）分だけ
	/// KifuMovesForTest が正しく巻き戻ることを確認する（Issue #156）。
	///
	/// 現在の実装では ScoreHistory.Count > 1 / _kifuMoveEntryCounts.Count > 0 というガードが
	/// 「実際に存在する件数」でループを自然に打ち切るため、undoCount の値（1 or 2 の誤り）に
	/// 関わらずこのテストは Green になる。それでも undoCount 自体が正しい値になることは、
	/// 将来ガード条件が変更された場合の不整合を防ぐ回帰防止として意味を持つ。
	/// パス条件: Undo 後に KifuMovesForTest が空であること。
	/// </summary>
	[Fact]
	public void Undo_AfterAiFirstMoveWhenHumanIsWhite_RemovesExactlyOneKifuEntry()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		vm.HumanColorIndex = 1; // 白に変更 → 再起動 → AI（黒）が先手
		Assert.True(aiMoved.Wait(Timeout));
		WaitForPieceCount(vm, 5);

		Assert.Single(vm.KifuMovesForTest); // 前提: AI の初手のみ 1 件記録されている

		vm.UndoCommand.Execute(null);

		Assert.Empty(vm.KifuMovesForTest);
	}

	/// <summary>
	/// Undo を挟んだ複数手の対局後、KifuMovesForTest を KifuPlayer に渡して再生すると
	/// 実際の盤面（EngineCurrentBoard）と完全一致することを確認する（結合テスト）。
	/// パス条件: KifuPlayer.GoToEnd() が例外を投げず、全 64 マスが実際の盤面と一致すること。
	/// </summary>
	[Fact]
	public void KifuPlayer_ReplayAfterUndo_MatchesActualBoard()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		int expectedPieces = vm.BlackScore + vm.WhiteScore;
		void PlayHumanMoveAndWaitForAi()
		{
			aiMoved.Reset();
			var move = vm.BoardSquares.First(sq => sq.IsValidMove).Position;
			vm.SquareClickedCommand.Execute(move);
			Assert.True(aiMoved.Wait(Timeout));
			expectedPieces += 2; // 人間 1 手 + AI 1 手で石が 2 つ増える
			WaitForPieceCount(vm, expectedPieces); // ProcessAIMoveAsync 内の MakeMove 完了を待つ
		}

		PlayHumanMoveAndWaitForAi(); // 1 手目（人間 + AI）
		PlayHumanMoveAndWaitForAi(); // 2 手目（人間 + AI）

		vm.UndoCommand.Execute(null); // 2 手目をまとめて取り消す
		expectedPieces -= 2;          // Undo で石数も 2 手分戻る

		PlayHumanMoveAndWaitForAi(); // 打ち直し（人間 + AI）

		var actualBoard = vm.EngineCurrentBoard;
		var record = new KifuRecord(1, DateTimeOffset.Now,
			PlayerColor.Black, DifficultyLevel.Easy,
			Result: null, vm.KifuMovesForTest.ToList(), new KifuFinalScore(0, 0));
		var player = new KifuPlayer(record);

		var ex = Record.Exception(() => player.GoToEnd());
		Assert.Null(ex);

		for (int r = 0; r < 8; r++)
			for (int c = 0; c < 8; c++)
				Assert.Equal(actualBoard.GetPiece(r, c), player.CurrentBoard.GetPiece(r, c));
	}

	// ========== #154: 終局時の架空パス記録防止 ==========

	/// <summary>
	/// 盤面が満杯で終局する着手（誰もパスしていない）の場合、棋譜収集用リストに
	/// 架空のパス記録が追加されず本手のみが記録されることを確認する（Issue #154 回帰）。
	/// パス条件: KifuMovesForTest が本手 1 件のみで IsPass が false であること。
	/// </summary>
	[Fact]
	public void MakeMove_FillingLastCellAndEndsGame_DoesNotRecordPhantomPass()
	{
		var board = new Board();
		for (int r = 0; r < 8; r++)
			for (int c = 0; c < 8; c++)
				board.SetPiece(r, c, PlayerColor.Black);
		board.SetPiece(0, 0, PlayerColor.Empty);
		board.SetPiece(0, 1, PlayerColor.White);

		using var vm = new GameViewModel(d => new FakeAI(d));
		vm.LoadStateForTest(board, PlayerColor.Black); // 人間=黒（既定）

		vm.SquareClickedCommand.Execute(new Position(0, 0)); // 盤面が埋まり終局。誰もパスしていない

		Assert.Single(vm.KifuMovesForTest);
		Assert.False(vm.KifuMovesForTest[0].IsPass);
	}

	// ========== #4: UndoCommand.CanExecute ==========

	/// <summary>
	/// 一手も打っていない開始直後は「戻す」を実行できないことを確認する（Issue #264）。
	/// パス条件: ゲーム進行中かつ AI 非思考中で、CanExecute が false であること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecute_FalseBeforeFirstMove()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		// デフォルト: 人間=黒（先手）、ゲーム進行中、AI 非思考中
		Assert.True(vm.IsGameInProgress);
		Assert.False(vm.IsAIThinking);
		Assert.False(vm.UndoCommand.CanExecute(null));
	}

	/// <summary>
	/// 着手して AI が応答した後は「戻す」を実行できるようになり、画面に再評価が通知されることを確認する（Issue #264）。
	/// パス条件: CanExecute が true で、最後の CanExecuteChanged の時点の CanExecute も true になること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecute_TrueAfterMoveAndAiResponse()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		bool? notified = null;
		vm.UndoCommand.CanExecuteChanged += (_, _) => notified = vm.UndoCommand.CanExecute(null);

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		WaitForPieceCount(vm, 6);
		// IsAIThinking の値の更新から通知までには間があるため、最後の通知値は一致するまで待つ
		TestWait.Until(() => !vm.IsAIThinking && notified == true, "最後の通知で「戻す」が有効になりませんでした");

		Assert.True(vm.UndoCommand.CanExecute(null));
	}

	/// <summary>
	/// 初手で相手がパスし手番が人間に残る場合も、「戻す」が有効になったと通知されることを確認する（Issue #264）。
	/// パス条件: 最後の CanExecuteChanged の時点で CanExecute が true であること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecuteChanged_EnablesAfterMoveWithOpponentPass()
	{
		var board = new Board();
		for (int r = 0; r < 8; r++)
			for (int c = 0; c < 8; c++)
				board.SetPiece(r, c, PlayerColor.Black);
		board.SetPiece(0, 0, PlayerColor.Empty);
		board.SetPiece(0, 1, PlayerColor.White);
		board.SetPiece(7, 7, PlayerColor.Empty);
		board.SetPiece(7, 6, PlayerColor.White);

		using var vm = new GameViewModel(d => new FakeAI(d));
		vm.LoadStateForTest(board, PlayerColor.Black);
		bool? notified = null;
		vm.UndoCommand.CanExecuteChanged += (_, _) => notified = vm.UndoCommand.CanExecute(null);

		vm.SquareClickedCommand.Execute(new Position(0, 0));

		Assert.True(notified);
	}

	/// <summary>
	/// 「戻す」で初期盤面に戻ると、再び無効になったと通知されることを確認する（Issue #264）。
	/// パス条件: Undo後の最後の CanExecuteChanged の時点と現在で CanExecute が false であること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecuteChanged_DisablesAfterUndoToInitial()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		vm.SquareClickedCommand.Execute(new Position(2, 3));
		WaitForPieceCount(vm, 6);
		TestWait.Until(() => !vm.IsAIThinking, "AI の手番が終わりませんでした");
		bool? notified = null;
		vm.UndoCommand.CanExecuteChanged += (_, _) => notified = vm.UndoCommand.CanExecute(null);

		vm.UndoCommand.Execute(null);

		Assert.False(notified);
		Assert.False(vm.UndoCommand.CanExecute(null));
	}

	/// <summary>
	/// 着手後に新規ゲームを始めると、無効になったと通知されることを確認する（Issue #264）。
	/// パス条件: 新規ゲーム後の最後の CanExecuteChanged の時点と現在で CanExecute が false であること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecuteChanged_DisablesAfterNewGame()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		vm.SquareClickedCommand.Execute(new Position(2, 3));
		WaitForPieceCount(vm, 6);
		TestWait.Until(() => !vm.IsAIThinking, "AI の手番が終わりませんでした");
		bool? notified = null;
		vm.UndoCommand.CanExecuteChanged += (_, _) => notified = vm.UndoCommand.CanExecute(null);

		vm.StartNewGame();

		Assert.False(notified);
		Assert.False(vm.UndoCommand.CanExecute(null));
	}

	/// <summary>
	/// 人間が白の場合、AI の初手直後は「戻す」を実行できないことを確認する（Issue #264）。
	/// 戻しても AI が打ち直すだけで、人間には何も起きないように見えるため。
	/// パス条件: AI の手番が終わった時点で CanExecute が false であること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecute_FalseAfterAiFirstMoveWhenHumanIsWhite()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		vm.HumanColorIndex = 1;
		WaitForPieceCount(vm, 5);
		TestWait.Until(() => !vm.IsAIThinking, "AI の手番が終わりませんでした");

		Assert.False(vm.UndoCommand.CanExecute(null));
	}

	/// <summary>
	/// 人間が白の場合も、人間が着手して AI が応答した後は「戻す」を実行できることを確認する（Issue #264）。
	/// パス条件: CanExecute が true であること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecute_TrueAfterHumanMoveWhenHumanIsWhite()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		vm.HumanColorIndex = 1;
		WaitForPieceCount(vm, 5);
		TestWait.Until(() => !vm.IsAIThinking, "AI の手番が終わりませんでした");

		vm.SquareClickedCommand.Execute(vm.BoardSquares.First(sq => sq.IsValidMove).Position);
		WaitForPieceCount(vm, 7);
		TestWait.Until(() => !vm.IsAIThinking, "AI の手番が終わりませんでした");

		Assert.True(vm.UndoCommand.CanExecute(null));
	}

	/// <summary>
	/// AI が思考中は UndoCommand.CanExecute が false を返すことを確認する。
	/// パス条件: BlockingFakeAI でブロック中に CanExecute が false であること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecute_FalseWhenAiThinking()
	{
		using var entered = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new BlockingFakeAI(d, entered));

		// 人間=白に変更 → AI（黒）が先手で思考開始してブロック
		vm.HumanColorIndex = 1;
		Assert.True(entered.Wait(Timeout));

		Assert.True(vm.IsAIThinking);
		Assert.False(vm.UndoCommand.CanExecute(null));
	}

	/// <summary>
	/// ゲームが進行中でない（IsGameInProgress=false）ときは UndoCommand.CanExecute が false を返すことを確認する。
	/// パス条件: AI ファクトリが例外を投げて IsGameInProgress=false になった後、CanExecute が false であること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecute_FalseWhenGameNotInProgress()
	{
		// AI ファクトリが例外を投げると StartNewGame が早期 return し IsGameInProgress=false になる
		using var vm = new GameViewModel(_ => throw new InvalidOperationException("AI unavailable"));
		Assert.False(vm.IsGameInProgress);
		Assert.False(vm.UndoCommand.CanExecute(null));
	}

	// ========== #11: AI エラー時のゲーム停止 ==========

	/// <summary>
	/// AI が GetBestMove で例外を投げると IsGameInProgress が false になり、
	/// StatusMessage に "AI エラー" が含まれることを確認する。
	/// パス条件: AI 例外後に IsGameInProgress=false かつ StatusMessage に "AI エラー" が含まれること。
	/// </summary>
	[Fact]
	public void AiError_SetsIsGameInProgressFalseAndUpdatesStatus()
	{
		using var aiErrored = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new ErrorFakeAI(d, aiErrored));

		// 人間（黒）が着手 → AI（白）の GetBestMove が例外を送出
		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(aiErrored.Wait(Timeout));

		// ProcessAIMoveAsync の catch ブロックがゲームを停止するまで待つ
		TestWait.Until(() => !vm.IsGameInProgress, "AI エラー後にゲームが停止しませんでした");

		Assert.False(vm.IsGameInProgress);
		Assert.Contains("AI エラー", vm.StatusMessage);
	}

	// ========== #56: AI が無効手(IsSuccess=false)を返した場合の停止 ==========

	/// <summary>
	/// AI が無効な手（有効手一覧に含まれない座標）を返した場合、盤面・手番が変化しないまま
	/// 次のターン処理を繰り返す無限ループにならず、エラー終了することを確認する。
	/// (0,0) はゲーム開始直後～序盤には常に無効（隣接石がなく挟めない）。
	/// パス条件: IsGameInProgress=false かつ StatusMessage に "AI の手が無効でした" が含まれること。
	/// </summary>
	[Fact]
	public void AiReturnsInvalidMove_StopsGameWithErrorMessage()
	{
		using var vm = new GameViewModel(d => new FixedMoveFakeAI(d, new Position(0, 0)));

		// 人間（黒）が着手 → AI（白）が無効な (0,0) を返す
		vm.SquareClickedCommand.Execute(new Position(2, 3));

		TestWait.Until(() => !vm.IsGameInProgress, "AI が無効手を返してもゲームが停止しませんでした");

		Assert.False(vm.IsGameInProgress);
		Assert.Contains("AI の手が無効でした", vm.StatusMessage);
	}

	/// <summary>
	/// CPU vs CPU モードで AI が無効な手を返した場合も、無限ループにならずエラー終了することを確認する。
	/// パス条件: IsGameInProgress=false かつ StatusMessage に "AI の手が無効でした" が含まれること。
	/// </summary>
	[Fact]
	public async Task CpuVsCpu_AiReturnsInvalidMove_StopsGameWithErrorMessage()
	{
		using var vm = new GameViewModel(
			aiFactory: d => new FixedMoveFakeAI(d, new Position(0, 0)),
			startDeferred: true,
			cpuVsCpuAiFactory: d => new FixedMoveFakeAI(d, new Position(0, 0)));
		vm.GameMode = GameMode.CpuVsCpu;
		vm.CpuVsCpuDelayMs = 0;

		await vm.StartNewGameAsync(); // IsPaused = true（開始ボタン待ち）
		vm.PauseCommand.Execute(null); // 開始

		await TestWait.UntilAsync(() => !vm.IsGameInProgress, "AI が無効手を返してもゲームが停止しませんでした");

		Assert.False(vm.IsGameInProgress);
		Assert.Contains("AI の手が無効でした", vm.StatusMessage);
	}

	// ========== #12: 無効クリック ==========

	/// <summary>
	/// AI 思考中に人間がマスをクリックしても盤面スコアが変わらないことを確認する（クリックが無視される）。
	/// パス条件: IsAIThinking=true の間にクリックしてもスコアが変化しないこと。
	/// </summary>
	[Fact]
	public void SquareClicked_WhenAiThinking_IsIgnored()
	{
		using var entered = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new BlockingFakeAI(d, entered));

		// 人間=白 → AI（黒）が先手で思考開始してブロック
		vm.HumanColorIndex = 1;
		Assert.True(entered.Wait(Timeout));
		Assert.True(vm.IsAIThinking);

		int totalBefore = vm.BlackScore + vm.WhiteScore;
		// 人間（白）が AI 思考中にクリックしても無視される（IsAIThinking ガード）
		vm.SquareClickedCommand.Execute(new Position(2, 3));

		Assert.Equal(totalBefore, vm.BlackScore + vm.WhiteScore);
		Assert.True(vm.IsAIThinking);
	}

	/// <summary>
	/// 有効でないマスへのクリックで MoveResult.Failure が StatusMessage に反映されることを確認する。
	/// パス条件: 無効手 (0,0) をクリック後に StatusMessage が "有効" を含む失敗メッセージになること。
	/// </summary>
	[Fact]
	public void SquareClicked_InvalidPosition_SetsStatusMessage()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));

		// 初期盤面で黒が (0,0) に打つのは無効手（挟める石がない）
		string statusBefore = vm.StatusMessage;
		vm.SquareClickedCommand.Execute(new Position(0, 0));

		// HandlePlayerMove が MoveResult.Failure を受け取り StatusMessage を更新する
		Assert.NotEqual(statusBefore, vm.StatusMessage);
		Assert.Contains("有効", vm.StatusMessage);
	}

	// ========== #Undo競合: CheckAndProcessNextTurnAsync 遅延中の Undo ==========

	/// <summary>
	/// CheckAndProcessNextTurnAsync の 500ms 遅延中に Undo が実行されても、
	/// 遅延明けの AI が「人間の手番のまま MakeMove」しないことを確認する（競合バグ回帰）。
	///
	/// バグ再現の仕掛け:
	///   FixedMoveFakeAI は色を問わず Position(2,3) を返す。
	///   (2,3) は初期盤面で黒（HumanColor）の有効手である。
	///   Undo 後に _currentPlayer=Black のまま ProcessAIMoveAsync が続行すると
	///   MakeMove((2,3)) が黒として成功し、スコアが 4/1 に変わる（バグ）。
	///   修正済みなら CurrentPlayer != AiColor ガードで弾かれ 2/2 のまま（グリーン）。
	///
	/// パス条件: Undo 後のスコアが初期値 BlackScore=2 / WhiteScore=2 のままであること。
	/// </summary>
	[Fact]
	public async Task UndoDuringAiDelay_DoesNotMakeMoveOnHumanTurn()
	{
		// (2,3) は初期盤面で黒の有効手 → Undo 後に黒手番のままこの手が通ると黒石が増える
		using var vm = new GameViewModel(d => new FixedMoveFakeAI(d, new Position(2, 3)));

		// 人間（黒）が (2,3) に着手 → CheckAndProcessNextTurnAsync が 500ms 遅延に入る
		vm.SquareClickedCommand.Execute(new Position(2, 3));

		// 遅延中に Undo を実行する。UI のボタンは無効だが（Issue #261）、Execute は
		// CanExecute を経由しないため、遅延明けの手番ガードを引き続き検証できる
		await Task.Delay(50); // 500ms 遅延の最中に Undo するための短い待ち（完了待ちではない）
		vm.UndoCommand.Execute(null);

		// 遅延完了 + ProcessAIMoveAsync の AI 待機（300ms）を過ぎるまで待機
		// 「Undo 後に旧遅延タスクが盤面を変えないこと」の検証のため、遅延 + AI 待機を過ぎるまで固定時間待つ
		// （観測できる完了シグナルが無い否定系。Issue #222）
		await Task.Delay(900);

		Assert.Equal(2, vm.BlackScore);
		Assert.Equal(2, vm.WhiteScore);
	}

	/// <summary>
	/// 待機中に Undo されて AI 処理を行わずに抜けた場合、思考中の状態が解除されることを確認する（Issue #261）。
	/// 解除されないと盤面のクリックが無視され続ける。
	/// パス条件: 待機明けに IsAIThinking が false になること。
	/// </summary>
	[Fact]
	public async Task UndoDuringAiDelay_ClearsAiThinking()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		vm.UndoCommand.Execute(null);

		await TestWait.UntilAsync(() => !vm.IsAIThinking, "IsAIThinking が解除されませんでした", TimeSpan.FromSeconds(3));
	}

	/// <summary>
	/// 着手直後の待機中に Undo されても、すぐの再着手は拒否され、AI の着手計算が二重起動しないことを
	/// 確認する（Issue #261）。UI の「戻す」は無効だが、再着手の経路を通すため Execute で直接 Undo する。
	/// パス条件: すぐの再着手では盤面が 2/2 のままで、待機明けの再着手後も GetBestMove の呼び出しが
	/// 1 回だけであること。
	/// </summary>
	[Fact]
	public async Task UndoAndReplayDuringAiDelay_RejectsReplayAndDoesNotRunAiTwice()
	{
		using var gate = new ManualResetEventSlim(false);
		var ai = new GatedCountingAI(gate);
		using var vm = new GameViewModel(_ => ai);

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		vm.UndoCommand.Execute(null);
		vm.SquareClickedCommand.Execute(new Position(2, 3));

		Assert.Equal(2, vm.BlackScore);
		Assert.Equal(2, vm.WhiteScore);

		await TestWait.UntilAsync(() => !vm.IsAIThinking, "IsAIThinking が解除されませんでした");
		vm.SquareClickedCommand.Execute(new Position(2, 3));
		await TestWait.UntilAsync(() => ai.CallCount >= 1, "AI の着手計算が始まりませんでした");
		// 「2 本目が走らないこと」の否定系検証のため、遅延 + AI 待機を過ぎるまで固定時間待つ
		await Task.Delay(1000);
		gate.Set();

		Assert.Equal(1, ai.CallCount);
	}

	/// <summary>
	/// 着手直後の AI の待機中は「戻す」を実行できないことを確認する（Issue #261）。
	/// パス条件: IsAIThinking が true で、UndoCommand.CanExecute が false であること。
	/// </summary>
	[Fact]
	public void UndoCommand_CanExecute_FalseDuringAiDelay()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));

		vm.SquareClickedCommand.Execute(new Position(2, 3));

		Assert.True(vm.IsAIThinking);
		Assert.False(vm.UndoCommand.CanExecute(null));
	}

	/// <summary>
	/// 新規ゲームの AI 準備中に前の盤面へ着手し、待機明けに AI が未生成だった場合でも、
	/// 準備完了後の新しいゲームが思考中のまま固まらないことを確認する（Issue #261）。
	/// 準備中に着手できること自体は Issue #286 で扱う。
	/// パス条件: 準備完了後に IsAIThinking が false になること。
	/// </summary>
	[Fact]
	public async Task MoveWhilePreparingAI_DoesNotLeaveNewGameThinking()
	{
		using var gate = new ManualResetEventSlim(true);
		using var vm = new GameViewModel(d =>
		{
			gate.Wait(Timeout);
			return new FakeAI(d);
		});

		gate.Reset();
		var starting = vm.StartNewGameAsync();
		vm.SquareClickedCommand.Execute(new Position(2, 3));
		await TestWait.UntilAsync(() => !vm.IsGameInProgress, "AI 未生成の検出に至りませんでした");
		gate.Set();
		await starting;

		Assert.False(vm.IsAIThinking);
	}

	/// <summary>
	/// 待機が終わった後、継続が実行される前にゲームが中断された場合、キャンセル済みの AI 処理が
	/// 状態を書き換えないことを確認する（PR #289 レビュー）。
	/// パス条件: 継続の実行後も StatusMessage が中断直後のままで、IsAIThinking が false であること。
	/// </summary>
	[Fact]
	public void CanceledAiTurn_DoesNotTouchStateAfterModeChange()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		vm.HumanColorIndex = 1; // 人間=白。中断後の初期盤面は AI（黒）の手番になる
		WaitForPieceCount(vm, 5);

		var context = new QueuedSynchronizationContext();
		var original = SynchronizationContext.Current;
		try
		{
			SynchronizationContext.SetSynchronizationContext(context);
			vm.SquareClickedCommand.Execute(vm.BoardSquares.First(sq => sq.IsValidMove).Position);
		}
		finally
		{
			SynchronizationContext.SetSynchronizationContext(original);
		}
		// 反転アニメーションと手番の待機の 2 つが完了し、継続が保留されるまで待つ
		TestWait.Until(() => context.PendingCount == 2, "待機が完了しませんでした");

		vm.GameMode = GameMode.CpuVsCpu;
		string statusAfterChange = vm.StatusMessage;
		context.RunPending();

		Assert.Equal(statusAfterChange, vm.StatusMessage);
		Assert.False(vm.IsAIThinking);
	}

	/// <summary>
	/// 人間=白で AI（黒）が初手を打った直後に Undo すると、初期盤面に戻り AI が再度先手を
	/// 打ち直すことを確認する（Issue #74 ソフトロック回帰）。
	/// 修正前は 2 回目の Undo が履歴不足で失敗し、手番が AI のまま誰も着手できず固まる。
	/// パス条件: Undo 後に AI の GetBestMove が再度呼ばれ、IsGameInProgress が true のままであること。
	/// </summary>
	[Fact]
	public void Undo_AfterAiFirstMoveWhenHumanIsWhite_RetriggersAiMove()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		vm.HumanColorIndex = 1; // 白に変更 → 再起動 → AI（黒）が先手
		Assert.True(aiMoved.Wait(Timeout));
		WaitForPieceCount(vm, 5); // ProcessAIMoveAsync 内の MakeMove 完了を待つ

		aiMoved.Reset();
		vm.UndoCommand.Execute(null); // 初期盤面に戻り、AI（黒）が再度着手を試みるはず

		Assert.True(aiMoved.Wait(Timeout)); // 修正前は AI が再度呼ばれずタイムアウトする
		Assert.True(vm.IsGameInProgress);
	}

	// ========== AiEngineLabel ==========

	/// <summary>
	/// 注入した AI の EngineName が AiEngineLabel に反映されることを確認する。
	/// パス条件: AiEngineLabel が FakeAI.EngineName（"AI: Fake"）と一致すること。
	/// </summary>
	[Fact]
	public void AiEngineLabel_ReflectsInjectedAiEngineName()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		Assert.Equal("AI: Fake", vm.AiEngineLabel);
	}

	// ========== IsSettingsEditable ==========

	/// <summary>
	/// 初手前（InitialState）はゲーム進行中でも IsSettingsEditable が true を返すことを確認する。
	/// パス条件: IsGameInProgress=true かつ IsSettingsEditable=true であること。
	/// </summary>
	[Fact]
	public void IsSettingsEditable_TrueAtGameStart_BeforeFirstMove()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		Assert.True(vm.IsGameInProgress);
		Assert.True(vm.IsSettingsEditable);
	}

	/// <summary>
	/// 人間が初手を打った後は IsSettingsEditable が false を返すことを確認する。
	/// BlockingFakeAI で AI をブロックし、着手後の状態を安定して検証する。
	/// パス条件: 人間着手後に IsGameInProgress=true かつ IsSettingsEditable=false であること。
	/// </summary>
	[Fact]
	public void IsSettingsEditable_FalseAfterFirstMove()
	{
		using var entered = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new BlockingFakeAI(d, entered));

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(entered.Wait(Timeout)); // AI がブロック中 = 着手済み

		Assert.True(vm.IsGameInProgress);
		Assert.False(vm.IsSettingsEditable);
	}

	// ========== BoardSquares 表示 ==========

	/// <summary>
	/// ゲーム開始直後、人間（黒）ターンでは初期有効手 4 マスのみ IsValidMove=true になることを確認する。
	/// 初期盤面で黒の有効手: (2,3), (3,2), (4,5), (5,4)。
	/// パス条件: IsValidMove=true のマスがこの 4 座標と完全一致すること。
	/// </summary>
	[Fact]
	public void BoardSquares_ValidMovesHighlighted_OnHumanTurn()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));

		var expected = new HashSet<Position>
		{
			new(2, 3), new(3, 2), new(4, 5), new(5, 4)
		};
		var actual = vm.BoardSquares
			.Where(sq => sq.IsValidMove)
			.Select(sq => sq.Position)
			.ToHashSet();

		Assert.Equal(expected, actual);
	}

	/// <summary>
	/// AI 思考中（IsAIThinking=true）は IsValidMove=true のマスが存在しないことを確認する。
	/// パス条件: BlockingFakeAI がブロック中に BoardSquares に IsValidMove=true のマスがないこと。
	/// </summary>
	[Fact]
	public void BoardSquares_NoValidMoveHighlighted_DuringAiThinking()
	{
		using var entered = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new BlockingFakeAI(d, entered));

		vm.HumanColorIndex = 1; // 白に変更 → AI（黒）が先手
		Assert.True(entered.Wait(Timeout));
		Assert.True(vm.IsAIThinking);

		Assert.DoesNotContain(vm.BoardSquares, sq => sq.IsValidMove);
	}

	/// <summary>
	/// 人間が (2,3) に着手した後、そのマスの Piece が Black になることを確認する。
	/// パス条件: 着手後に BoardSquares[(2,3)].Piece が PlayerColor.Black であること。
	/// </summary>
	[Fact]
	public void BoardSquares_StoneAppears_AfterHumanMove()
	{
		using var entered = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new BlockingFakeAI(d, entered));

		var target = vm.BoardSquares.First(sq => sq.Position == new Position(2, 3));
		Assert.Equal(PlayerColor.Empty, target.Piece); // 着手前は空

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(entered.Wait(Timeout));

		Assert.Equal(PlayerColor.Black, target.Piece);
	}

	// ========== スコア更新 ==========

	/// <summary>
	/// 人間が有効手に着手するとスコア（BlackScore / WhiteScore）が変化することを確認する。
	/// 黒が (2,3) に置くと (3,3) の白を裏返す: 黒 2→4, 白 2→1。
	/// パス条件: BlackScore=4, WhiteScore=1 になること。
	/// </summary>
	[Fact]
	public void Score_IncreasesAfterHumanMove()
	{
		using var entered = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new BlockingFakeAI(d, entered));

		Assert.Equal(2, vm.BlackScore);
		Assert.Equal(2, vm.WhiteScore);

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(entered.Wait(Timeout));

		Assert.Equal(4, vm.BlackScore);
		Assert.Equal(1, vm.WhiteScore);
	}

	// ========== CurrentPlayerDisplay ==========

	/// <summary>
	/// ゲーム開始直後、人間（黒）ターンの CurrentPlayerDisplay が正しい文字列を返すことを確認する。
	/// パス条件: CurrentPlayerDisplay が "あなた（黒）のターン" であること。
	/// </summary>
	[Fact]
	public void CurrentPlayerDisplay_ShowsHumanTurnText_AtGameStart()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		Assert.Equal("あなた（黒） のターン", vm.CurrentPlayerDisplay);
	}

	/// <summary>
	/// AI（黒）が先手で思考中の CurrentPlayerDisplay が AI ターン文字列を返すことを確認する。
	/// パス条件: BlockingFakeAI がブロック中に CurrentPlayerDisplay が "AI（黒）のターン" であること。
	/// </summary>
	[Fact]
	public void CurrentPlayerDisplay_ShowsAiTurnText_WhenAiThinking()
	{
		using var entered = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new BlockingFakeAI(d, entered));

		vm.HumanColorIndex = 1; // 白に変更 → AI（黒）が先手
		Assert.True(entered.Wait(Timeout));

		Assert.Equal("AI（黒） のターン", vm.CurrentPlayerDisplay);
	}

	// ========== ゲーム外クリック ==========

	/// <summary>
	/// IsGameInProgress=false のとき SquareClicked しても StatusMessage が変わらないことを確認する。
	/// パス条件: AI 起動失敗後にクリックしても StatusMessage が変化しないこと。
	/// </summary>
	[Fact]
	public void SquareClicked_WhenGameNotInProgress_IsIgnored()
	{
		using var vm = new GameViewModel(_ => throw new InvalidOperationException("AI unavailable"));
		Assert.False(vm.IsGameInProgress);

		string statusBefore = vm.StatusMessage;
		vm.SquareClickedCommand.Execute(new Position(2, 3));

		Assert.Equal(statusBefore, vm.StatusMessage);
	}

	// ========== StatusMessage ==========

	/// <summary>
	/// ゲーム開始後の StatusMessage に「ゲーム開始」と人間・AI の色情報が含まれることを確認する。
	/// パス条件: StatusMessage に "ゲーム開始" が含まれること。
	/// </summary>
	[Fact]
	public void StatusMessage_ContainsGameStartInfo_AfterNewGame()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		Assert.Contains("ゲーム開始", vm.StatusMessage);
	}

	// ========== ヒント機能テスト ==========

	/// <summary>
	/// IsHintEnabled が false（デフォルト）の時、全マスの IsHint が false のこと。
	/// パス条件: ゲーム開始後に BoardSquares の全要素で IsHint = false であること。
	/// </summary>
	[Fact]
	public void HintDisabled_AllSquaresIsHintFalse()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));

		Assert.False(vm.IsHintEnabled);
		Assert.All(vm.BoardSquares, sq => Assert.False(sq.IsHint));
	}

	/// <summary>
	/// IsHintEnabled を true にした後、人間のターン（黒、初期盤面）で
	/// いずれか 1 マスの IsHint が true になること。
	/// パス条件: 非同期でヒント計算が完了後、IsHint=true のマスがちょうど 1 つあること。
	/// </summary>
	[Fact]
	public async Task HintEnabled_HumanTurn_ExactlyOneSquareIsHint()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		// デフォルトは人間=黒（先手）で人間ターンから開始

		vm.IsHintEnabled = true;
		await TestWait.UntilAsync(() => vm.BoardSquares.Any(sq => sq.IsHint), "ヒントが表示されませんでした");

		Assert.Single(vm.BoardSquares, sq => sq.IsHint);
	}

	/// <summary>
	/// ヒントが有効な状態で IsHintEnabled を false にすると、全マスの IsHint が false になること。
	/// パス条件: IsHintEnabled を false にした後、全 BoardSquares で IsHint = false であること。
	/// </summary>
	[Fact]
	public async Task HintEnabled_ThenDisabled_AllSquaresIsHintFalse()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));

		vm.IsHintEnabled = true;
		await TestWait.UntilAsync(() => vm.BoardSquares.Any(sq => sq.IsHint), "ヒントが表示されませんでした");

		vm.IsHintEnabled = false;
		await TestWait.UntilAsync(() => vm.BoardSquares.All(sq => !sq.IsHint), "ヒントがクリアされませんでした");

		Assert.All(vm.BoardSquares, sq => Assert.False(sq.IsHint));
	}

	/// <summary>
	/// AI ターン終了後（人間が着手 → AI が応答 → 再び人間ターン）にヒントが更新されること。
	/// パス条件: AI 着手後に再び人間ターンになると IsHint=true のマスがちょうど 1 つあること。
	/// </summary>
	[Fact]
	public async Task HintEnabled_AfterAiMove_HintRefreshed()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		vm.IsHintEnabled = true;
		await TestWait.UntilAsync(() => vm.BoardSquares.Any(sq => sq.IsHint), "初期ヒントが表示されませんでした");

		// 人間（黒）が着手
		var humanMove = vm.BoardSquares.First(sq => sq.IsValidMove).Position;
		vm.SquareClickedCommand.Execute(humanMove);

		// AI（白）が応答して再び人間ターンになり、ヒントが更新されるまで待つ
		await TestWait.UntilAsync(
			() => vm.BlackScore + vm.WhiteScore == 6 && vm.BoardSquares.Count(sq => sq.IsHint) == 1,
			"AI 着手後にヒントが更新されませんでした");

		// 人間ターンに戻ったらヒントが更新されているはず
		Assert.Single(vm.BoardSquares, sq => sq.IsHint);
	}

	// ========== #60: IsLastMove（直前の着手位置マーカー） ==========

	/// <summary>
	/// 人間が (2,3) に着手すると、そのマスのみ IsLastMove が true になることを確認する。
	/// パス条件: IsLastMove=true のマスが (2,3) の 1 つだけであること。
	/// </summary>
	[Fact]
	public void HumanMove_SetsIsLastMoveOnMovedSquareOnly()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));

		vm.SquareClickedCommand.Execute(new Position(2, 3));

		var lastMoveSquares = vm.BoardSquares.Where(sq => sq.IsLastMove).Select(sq => sq.Position).ToList();
		Assert.Equal(new[] { new Position(2, 3) }, lastMoveSquares);
	}

	/// <summary>
	/// AI が応答着手すると、IsLastMove が AI の着手マスに移り、人間の着手マスは false に戻ることを確認する。
	/// パス条件: IsLastMove=true のマスがちょうど 1 つ、かつ (2,3) ではなく白石のマスであること。
	/// </summary>
	[Fact]
	public void AiMove_MovesIsLastMoveToAiSquare()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(aiMoved.Wait(Timeout));
		WaitForPieceCount(vm, 6); // ProcessAIMoveAsync 内の MakeMove 完了を待つ

		var lastMove = Assert.Single(vm.BoardSquares, sq => sq.IsLastMove);
		Assert.NotEqual(new Position(2, 3), lastMove.Position);
		Assert.Equal(PlayerColor.White, lastMove.Piece);
	}

	/// <summary>
	/// 人間の 2 手目着手後、IsLastMove が 2 手目のマスに移り、1 手目・AI の応答手は false に戻ることを確認する。
	/// パス条件: IsLastMove=true のマスが 2 手目の 1 つだけであること。
	/// </summary>
	[Fact]
	public void SecondHumanMove_MovesIsLastMoveAwayFromPreviousMoves()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		vm.SquareClickedCommand.Execute(new Position(2, 3)); // 1 手目（人間）
		Assert.True(aiMoved.Wait(Timeout));
		WaitForPieceCount(vm, 6);
		aiMoved.Reset();

		var secondMove = vm.BoardSquares.First(sq => sq.IsValidMove).Position;
		vm.SquareClickedCommand.Execute(secondMove); // 2 手目（人間）

		var lastMoveSquares = vm.BoardSquares.Where(sq => sq.IsLastMove).Select(sq => sq.Position).ToList();
		Assert.Equal(new[] { secondMove }, lastMoveSquares);
	}

	/// <summary>
	/// 人間の 2 手目を Undo すると、IsLastMove が AI の応答手（1 つ前の着手）に戻ることを確認する。
	/// パス条件: Undo 後の IsLastMove=true のマスが AI の応答手の座標と一致すること。
	/// </summary>
	[Fact]
	public void Undo_AfterSecondHumanMove_RestoresIsLastMoveToPreviousAiMove()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		vm.SquareClickedCommand.Execute(new Position(2, 3)); // 1 手目（人間）
		Assert.True(aiMoved.Wait(Timeout));
		WaitForPieceCount(vm, 6);
		var aiMovePosition = Assert.Single(vm.BoardSquares, sq => sq.IsLastMove).Position;

		aiMoved.Reset();
		var secondMove = vm.BoardSquares.First(sq => sq.IsValidMove).Position;
		vm.SquareClickedCommand.Execute(secondMove); // 2 手目（人間）、AI はまだ応答していない

		vm.UndoCommand.Execute(null); // 2 手目のみが取り消される

		var lastMove = Assert.Single(vm.BoardSquares, sq => sq.IsLastMove);
		Assert.Equal(aiMovePosition, lastMove.Position);
	}

	/// <summary>
	/// 人間+AI の 2 手を Undo で初期状態まで巻き戻すと、全マスの IsLastMove が false になることを確認する。
	/// パス条件: Undo 後に IsLastMove=true のマスが 1 つも存在しないこと。
	/// </summary>
	[Fact]
	public void Undo_BackToInitialState_ClearsIsLastMoveOnAllSquares()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(aiMoved.Wait(Timeout));
		WaitForPieceCount(vm, 6);

		vm.UndoCommand.Execute(null); // 人間+AI の 2 手がまとめて取り消され初期状態に戻る

		Assert.DoesNotContain(vm.BoardSquares, sq => sq.IsLastMove);
	}

	/// <summary>
	/// 新規ゲーム開始直後は、直前のゲームの IsLastMove が残っていないことを確認する。
	/// パス条件: StartNewGame() 直後に IsLastMove=true のマスが 1 つも存在しないこと。
	/// </summary>
	[Fact]
	public void StartNewGame_ClearsIsLastMoveFromPreviousGame()
	{
		using var aiMoved = new ManualResetEventSlim(false);
		using var vm = new GameViewModel(d => new FakeAI(d, () => aiMoved.Set()));

		vm.SquareClickedCommand.Execute(new Position(2, 3));
		Assert.True(aiMoved.Wait(Timeout));
		WaitForPieceCount(vm, 6);

		vm.StartNewGame();

		Assert.DoesNotContain(vm.BoardSquares, sq => sq.IsLastMove);
	}

	// ===== ヒント AI の並行実行（Issue #117） =====

	/// <summary>
	/// 古い（遅い）ヒント要求が新しい（速い）要求より後に完了しても、
	/// 表示中の新しいヒント結果を上書きしないことを確認する。
	/// パス条件: 遅延要求を解放した後も、新しい要求の結果マスのみ IsHint=true であること。
	/// </summary>
	[Fact]
	public async Task RefreshHintAsync_StaleSlowerRequest_DoesNotOverwriteNewerResult()
	{
		using var gate = new ManualResetEventSlim(false);
		int callCount = 0;
		var staleMove = new Position(2, 3);
		var freshMove = new Position(3, 2);

		using var vm = new GameViewModel(
			d => new FakeAI(d),
			hintAiFactory: d =>
			{
				callCount++;
				// 1 回目（古い要求）は gate が解放されるまでブロックする。
				// 2 回目以降（新しい要求）は即座に完了する。
				return callCount == 1
					? new HintFakeAI(d, staleMove, gate)
					: new HintFakeAI(d, freshMove);
			});

		vm.IsHintEnabled = true;  // 1 回目のヒント要求発火（ブロック中）
		vm.IsHintEnabled = false; // ClearHint のみ（新規要求なし）
		vm.IsHintEnabled = true;  // 2 回目のヒント要求発火（即完了）

		// 2 回目（新しい要求）の完了を待つ
		await TestWait.UntilAsync(
			() => vm.BoardSquares.Single(s => s.Position.Equals(freshMove)).IsHint,
			"新しいヒント要求の結果が表示されませんでした");

		// 1 回目（古い要求）を解放して完了させる
		gate.Set();
		// 古い要求が「結果を上書きしないこと」の否定系検証のため、固定時間待つ（Issue #222）
		await Task.Delay(300);

		Assert.False(vm.BoardSquares.Single(s => s.Position.Equals(staleMove)).IsHint);
		Assert.True(vm.BoardSquares.Single(s => s.Position.Equals(freshMove)).IsHint);
	}

	/// <summary>
	/// ヒントを短時間に連続してトリガーしても例外なく動作することを確認する
	/// （旧実装では単一インスタンス共有の置換表破損により InvalidOperationException 等が起こり得た）。
	/// パス条件: 10 回連続トリガーしても例外が伝播しないこと。
	/// </summary>
	[Fact]
	public async Task IsHintEnabled_RapidToggling_DoesNotThrow()
	{
		using var vm = new GameViewModel(
			d => new FakeAI(d),
			hintAiFactory: d => new AlphaBetaAI(d));

		var exception = await Record.ExceptionAsync(async () =>
		{
			for (int i = 0; i < 10; i++)
			{
				vm.IsHintEnabled = false;
				vm.IsHintEnabled = true;
			}
			await Task.Delay(200); // 非同期ヒント計算が例外を出さないことの否定系検証（Issue #222）
		});

		Assert.Null(exception);
	}

	// ===== Index プロパティ・補助プロパティ（Issue #202） =====

	/// <summary>
	/// GameModeIndex が GameMode と双方向に対応することを確認する。
	/// パス条件: 0 → HumanVsCpu、1 → CpuVsCpu を get/set 双方で確認できること。
	/// </summary>
	[Fact]
	public void GameModeIndex_RoundTrips_WithGameMode()
	{
		using var vm = new GameViewModel(d => new FakeAI(d), startDeferred: true);

		vm.GameModeIndex = 1;
		Assert.Equal(GameMode.CpuVsCpu, vm.GameMode);
		Assert.Equal(1, vm.GameModeIndex);

		vm.GameModeIndex = 0;
		Assert.Equal(GameMode.HumanVsCpu, vm.GameMode);
		Assert.Equal(0, vm.GameModeIndex);
	}

	/// <summary>
	/// BlackDifficultyIndex / WhiteDifficultyIndex の get が設定値を正しく反映することを確認する。
	/// パス条件: 設定した DifficultyLevel に対応する整数値が get で返ること。
	/// </summary>
	[Fact]
	public void BlackAndWhiteDifficultyIndex_Get_ReflectsSetValue()
	{
		using var vm = new GameViewModel(d => new FakeAI(d), startDeferred: true);

		vm.BlackDifficulty = DifficultyLevel.Expert;
		vm.WhiteDifficulty = DifficultyLevel.Beginner;

		Assert.Equal((int)DifficultyLevel.Expert, vm.BlackDifficultyIndex);
		Assert.Equal((int)DifficultyLevel.Beginner, vm.WhiteDifficultyIndex);
	}

	/// <summary>
	/// CpuVsCpuDelayIndex が範囲外の値を 0〜3 にクランプすることを確認する。
	/// パス条件: -1 → 0、4 → 3 にクランプされ、CpuVsCpuDelayMs も対応する値になること。
	/// </summary>
	[Fact]
	public void CpuVsCpuDelayIndex_OutOfRangeValues_AreClamped()
	{
		using var vm = new GameViewModel(d => new FakeAI(d), startDeferred: true);

		vm.CpuVsCpuDelayIndex = -1;
		Assert.Equal(0, vm.CpuVsCpuDelayIndex);
		Assert.Equal(500, vm.CpuVsCpuDelayMs);

		vm.CpuVsCpuDelayIndex = 4;
		Assert.Equal(3, vm.CpuVsCpuDelayIndex);
		Assert.Equal(3000, vm.CpuVsCpuDelayMs);
	}

	/// <summary>
	/// CpuVsCpuDelayIndex に範囲内の値を設定すると、対応する CpuVsCpuDelayMs が反映されることを確認する。
	/// パス条件: インデックス 2（2000ms）を設定すると CpuVsCpuDelayMs が 2000 になること。
	/// </summary>
	[Fact]
	public void CpuVsCpuDelayIndex_InRangeValue_SetsCorrespondingDelayMs()
	{
		using var vm = new GameViewModel(d => new FakeAI(d), startDeferred: true);

		vm.CpuVsCpuDelayIndex = 2;

		Assert.Equal(2, vm.CpuVsCpuDelayIndex);
		Assert.Equal(2000, vm.CpuVsCpuDelayMs);
	}

	/// <summary>
	/// ゲーム開始前（未着手）は IsTimeLimitEditable が true であることを確認する。
	/// パス条件: StartNewGame 直後（IsInitialState）で true であること。
	/// </summary>
	[Fact]
	public void IsTimeLimitEditable_BeforeFirstMove_IsTrue()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));

		Assert.True(vm.IsTimeLimitEditable);
	}

	/// <summary>
	/// 1 手打った後は IsTimeLimitEditable が false になることを確認する。
	/// パス条件: 着手後（IsInitialState が false）で false であること。
	/// </summary>
	[Fact]
	public void IsTimeLimitEditable_AfterFirstMove_IsFalse()
	{
		using var vm = new GameViewModel(d => new FakeAI(d));
		var validMoves = OthelloRules.GetValidMoves(vm.EngineCurrentBoard, PlayerColor.Black);

		vm.SquareClickedCommand.Execute(validMoves[0]);

		Assert.False(vm.IsTimeLimitEditable);
	}

	/// <summary>
	/// RemainingSeconds が 0 のとき IsTimerWarning が false、
	/// 10 秒以下のとき true になることを確認する。
	/// パス条件: 制限時間 OFF（RemainingSeconds=0）で false、
	/// 制限時間 ON かつ TimeLimitSeconds=10 で true であること。
	/// </summary>
	[Fact]
	public void IsTimerWarning_ReflectsRemainingSecondsThreshold()
	{
		using var vm = new GameViewModel(d => new FakeAI(d), startDeferred: true, settings: new OthelloSettings(), settingsFilePath: TestEnvironmentIsolation.NewSettingsFilePath())
		{
			IsTimeLimitEnabled = false,
		};
		vm.StartNewGame();
		Assert.False(vm.IsTimerWarning);

		using var vmWarning = new GameViewModel(d => new FakeAI(d), startDeferred: true, settings: new OthelloSettings(), settingsFilePath: TestEnvironmentIsolation.NewSettingsFilePath())
		{
			IsTimeLimitEnabled = true,
			TimeLimitSeconds = 10,
		};
		vmWarning.StartNewGame();
		Assert.True(vmWarning.IsTimerWarning);
	}

	/// <summary>
	/// RemainingSecondsText が "{RemainingSeconds}秒" 形式の文字列を返すことを確認する。
	/// パス条件: TimeLimitSeconds=15 で開始した直後、"15秒" を返すこと。
	/// </summary>
	[Fact]
	public void RemainingSecondsText_FormatsWithSecondsSuffix()
	{
		using var vm = new GameViewModel(d => new FakeAI(d), startDeferred: true, settings: new OthelloSettings(), settingsFilePath: TestEnvironmentIsolation.NewSettingsFilePath())
		{
			IsTimeLimitEnabled = true,
			TimeLimitSeconds = 15,
		};

		vm.StartNewGame();

		Assert.Equal("15秒", vm.RemainingSecondsText);
	}

	// ===== aiFactory 例外時のエラー経路（Issue #202） =====

	/// <summary>
	/// StartNewGame()（同期）で aiFactory が例外を投げると、StatusMessage にエラーが設定され
	/// IsGameInProgress が false になることを確認する。
	/// パス条件: StatusMessage に "AI の起動に失敗しました" を含み、IsGameInProgress が false であること。
	/// </summary>
	[Fact]
	public void StartNewGame_AiFactoryThrows_SetsErrorStatusAndStopsGame()
	{
		using var vm = new GameViewModel(
			_ => throw new InvalidOperationException("起動失敗"),
			startDeferred: true);

		vm.StartNewGame();

		Assert.Contains("AI の起動に失敗しました", vm.StatusMessage);
		Assert.False(vm.IsGameInProgress);
	}

	/// <summary>
	/// StartNewGameAsync()（非同期、Human vs CPU）で aiFactory が例外を投げると、
	/// StatusMessage にエラーが設定され IsGameInProgress が false になることを確認する。
	/// パス条件: StatusMessage に "AI の起動に失敗しました" を含み、IsGameInProgress が false であること。
	/// </summary>
	[Fact]
	public async Task StartNewGameAsync_AiFactoryThrows_SetsErrorStatusAndStopsGame()
	{
		using var vm = new GameViewModel(
			_ => throw new InvalidOperationException("起動失敗"),
			startDeferred: true);

		await vm.StartNewGameAsync();

		Assert.Contains("AI の起動に失敗しました", vm.StatusMessage);
		Assert.False(vm.IsGameInProgress);
	}
}

// ========== テスト専用 AI モック ==========
// （ErrorFakeAI は GetBestMove を呼ぶと例外を送出し、aiErrored イベントを発火する）
file sealed class ErrorFakeAI : IAIStrategy
{
	private readonly ManualResetEventSlim _errored;
	public DifficultyLevel Difficulty { get; }
	public string EngineName => "AI: Error";

	public ErrorFakeAI(DifficultyLevel difficulty, ManualResetEventSlim errored)
	{
		Difficulty = difficulty;
		_errored = errored;
	}

	public Position GetBestMove(Board board, PlayerColor playerColor)
	{
		_errored.Set();
		throw new InvalidOperationException("AI エラーのシミュレーション");
	}
}

/// <summary>
/// gate が解放されるまで GetBestMove をブロックし、呼び出し回数を記録する AI モック。
/// AI の着手計算が二重起動していないか（Issue #261）の検証に使用する。
/// </summary>
file sealed class GatedCountingAI(ManualResetEventSlim gate) : IAIStrategy
{
	private int _callCount;

	public DifficultyLevel Difficulty => DifficultyLevel.Medium;
	public string EngineName => "AI: GatedCounting";
	public int CallCount => Volatile.Read(ref _callCount);

	public Position GetBestMove(Board board, PlayerColor playerColor)
	{
		Interlocked.Increment(ref _callCount);
		gate.Wait(TimeSpan.FromSeconds(10));
		return OthelloRules.GetValidMoves(board, playerColor)[0];
	}
}

/// <summary>
/// 色を問わず常に指定した固定座標を返す AI モック。
/// 「白手番として呼ばれたのに黒の有効手座標を返す」状況を再現し、
/// Undo 競合バグ（CurrentPlayer ガードなし）のテストに使用する。
/// </summary>
file sealed class FixedMoveFakeAI(DifficultyLevel difficulty, Position fixedMove) : IAIStrategy
{
	public DifficultyLevel Difficulty { get; } = difficulty;
	public string EngineName => "AI: FixedMove";
	public Position GetBestMove(Board board, PlayerColor playerColor) => fixedMove;
}

/// <summary>
/// 常に指定した固定座標を返すヒント AI モック。
/// gate（ManualResetEventSlim）を渡すと、それが解放されるまで GetBestMove をブロックする。
/// ヒント計算の並行実行（Issue #117）で「古い要求が新しい要求より遅く完了する」状況を再現するために使う。
/// </summary>
file sealed class HintFakeAI(DifficultyLevel difficulty, Position move, ManualResetEventSlim? gate = null) : IAIStrategy
{
	public DifficultyLevel Difficulty { get; } = difficulty;
	public string EngineName => "AI: HintFake";

	public Position GetBestMove(Board board, PlayerColor playerColor)
	{
		gate?.Wait();
		return move;
	}
}

/// <summary>
/// GetBestMove に渡された Board 参照をそのまま記録するモック AI。
/// 呼び出し元が生の可変参照ではなく Clone を渡しているかを検証するために使う（Issue #166）。
/// </summary>
file sealed class BoardCapturingFakeAI(DifficultyLevel difficulty, ManualResetEventSlim? moved = null) : IAIStrategy
{
	public Board? ReceivedBoard;
	public DifficultyLevel Difficulty { get; } = difficulty;
	public string EngineName => "AI: BoardCapturing";

	public Position GetBestMove(Board board, PlayerColor playerColor)
	{
		ReceivedBoard = board;
		var move = OthelloRules.GetValidMoves(board, playerColor)[0];
		moved?.Set();
		return move;
	}
}
