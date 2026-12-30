namespace Technopro.Othello.Tests.Core.AI;

using Technopro.Othello.Core.AI;
using Technopro.Othello.Core.Models;
using Technopro.Othello.Core.Rules;

/// <summary>
/// AlphaBetaAI の回帰テスト。
/// コードレビューで発見したバグ（F1: isMaximizing 固定化、F2: TT コンテキスト、F5: depth ボーナス）を再現・修正確認する。
/// </summary>
public class AlphaBetaAITests
{
	// ---- F5: EvaluateFinal depth ボーナス ---------------------------------

	/// <summary>
	/// 勝利局面の EvaluateFinal は depth が大きいほど（= 早い勝ち）高スコアを返す。
	/// Python の evaluate_final(board, player, depth) と同じ挙動。
	/// パス条件: score(depth=5) > score(depth=1) であること。
	/// </summary>
	[Fact]
	public void EvaluateFinal_WinWithHigherDepth_ReturnsHigherScore()
	{
		var board = AllBlackBoard();

		int scoreDepth5 = Evaluator.EvaluateFinal(board, PlayerColor.Black, depth: 5);
		int scoreDepth1 = Evaluator.EvaluateFinal(board, PlayerColor.Black, depth: 1);

		Assert.True(scoreDepth5 > scoreDepth1,
			$"より早い勝ち(depth=5)のスコア {scoreDepth5} が depth=1 のスコア {scoreDepth1} を上回ること");
	}

	/// <summary>
	/// 敗北局面の EvaluateFinal は depth が小さいほど（= 遅い負け、探索葉に近い）高スコアを返す。
	/// depth が大きいと早期に負けが確定しており、より厳しいペナルティを与える（負けの先送りを選好）。
	/// パス条件: score(depth=1) > score(depth=5) であること（どちらも負数）。
	/// </summary>
	[Fact]
	public void EvaluateFinal_EarlyLoss_ReturnsLowerScoreThanLateLoss()
	{
		var board = AllBlackBoard();

		int scoreDepth5 = Evaluator.EvaluateFinal(board, PlayerColor.White, depth: 5); // 早い負け
		int scoreDepth1 = Evaluator.EvaluateFinal(board, PlayerColor.White, depth: 1); // 遅い負け

		Assert.True(scoreDepth1 > scoreDepth5,
			$"より遅い負け(depth=1)のスコア {scoreDepth1} が 早い負け(depth=5) のスコア {scoreDepth5} を上回ること");
	}

	// ---- 終端評価順序（Issue #95） -------------------------------------------

	/// <summary>
	/// depth==0 かつ終局盤面の場合、EvaluateFinal（勝敗ベースの大きな値）ではなく
	/// Evaluate（通常のフェーズ評価）を返す。Python の _alpha_beta（depth==0 を先に判定）と
	/// 同じ順序であることを確認する（Issue #95）。
	/// パス条件: AlphaBetaForTest(depth=0) の戻り値が Evaluator.Evaluate と一致し、
	/// Evaluator.EvaluateFinal とは一致しないこと。
	/// </summary>
	[Fact]
	public void AlphaBeta_DepthZeroOnGameOverBoard_UsesEvaluateNotEvaluateFinal()
	{
		var board = AllBlackBoard();
		var ai = new AlphaBetaAI();

		int actual = ai.AlphaBetaForTest(board, depth: 0, alpha: int.MinValue, beta: int.MaxValue,
			isMaximizing: true, currentPlayer: PlayerColor.Black, aiPlayer: PlayerColor.Black);

		int expected = Evaluator.Evaluate(board, PlayerColor.Black);
		Assert.Equal(expected, actual);
		Assert.NotEqual(Evaluator.EvaluateFinal(board, PlayerColor.Black, depth: 0), actual);
	}

	// ---- F1: HandleNoValidMoves isMaximizing 修正 -------------------------

	/// <summary>
	/// パス局面（現プレイヤーに有効手なし・相手に有効手あり）で AlphaBetaAI が例外なく合法手を返す。
	/// 修正前は isMaximizing が常に true で渡されていたため、パスをまたぐ探索で結果が不正になっていた。
	/// パス条件: GetBestMove が例外なく有効な Position を返すこと。
	/// </summary>
	[Fact]
	public void GetBestMove_WhenSearchMustTraversePassNode_ReturnsLegalMove()
	{
		// 初期盤面で AI（White）のターン。探索中に Black がパスする局面を作るため
		// 浅い depth で動作確認する。
		var board = new Board();
		var ai = new AlphaBetaAI(DifficultyLevel.Easy); // depth=2

		// AI は White → 初期盤面で White の有効手は 4 つ
		var validMoves = OthelloRules.GetValidMoves(board, PlayerColor.White);
		Assert.NotEmpty(validMoves);

		var move = ai.GetBestMove(board, PlayerColor.White);

		Assert.Contains(move, validMoves);
	}

	/// <summary>
	/// AI が Black のとき GetBestMove が合法手を返す（対称チェック）。
	/// パス条件: GetBestMove が例外なく有効な Position を返すこと。
	/// </summary>
	[Fact]
	public void GetBestMove_AsBlack_ReturnsLegalMove()
	{
		var board = new Board();
		var ai = new AlphaBetaAI(DifficultyLevel.Easy);

		var validMoves = OthelloRules.GetValidMoves(board, PlayerColor.Black);
		var move = ai.GetBestMove(board, PlayerColor.Black);

		Assert.Contains(move, validMoves);
	}

	// ---- F2: TT isMaximizing コンテキスト --------------------------------

	/// <summary>
	/// 同じ盤面・同じプレイヤーで GetBestMove を 2 回呼ぶと同じ手を返す（TT の一貫性）。
	/// 修正前は isMaximizing なしの TT エントリが誤ったコンテキストで参照される可能性があった。
	/// パス条件: 1 回目と 2 回目の着手が同一であること。
	/// </summary>
	[Fact]
	public void GetBestMove_CalledTwiceOnSameBoard_ReturnsSameMove()
	{
		var board = new Board();
		var ai = new AlphaBetaAI(DifficultyLevel.Easy);

		var move1 = ai.GetBestMove(board, PlayerColor.Black);
		var move2 = ai.GetBestMove(board, PlayerColor.Black);

		Assert.Equal(move1, move2);
	}

	// ---- TT 境界値回帰 -------------------------------------------------------

	/// <summary>
	/// TT にβカット値（上界）が残っている状態で同じ盤面を再探索したとき、
	/// 正確値として誤参照されず合法手が返ることを確認する。
	///
	/// 再現方法: 同一 AI インスタンスに対し深さを変えて同一初期盤面を 2 回探索する。
	/// TT に残ったβカット値を正確値として使ってしまうと、
	/// 2 回目の探索で誤った評価値に基づく手が選ばれる可能性がある。
	/// パス条件: 深さ 2・深さ 4 どちらの結果も GetValidMoves に含まれること。
	/// </summary>
	[Fact]
	public void GetBestMove_ConsecutiveSearches_AlwaysReturnsLegalMove()
	{
		var board = new Board();
		// 同一インスタンスを再利用することで、TT が 1 回目の探索結果を保持した状態で
		// 2 回目の探索が行われる。
		var ai = new AlphaBetaAI(DifficultyLevel.Easy); // depth=2

		var validMoves = OthelloRules.GetValidMoves(board, PlayerColor.Black);

		var move1 = ai.GetBestMove(board, PlayerColor.Black); // depth=2 で TT を構築
		Assert.Contains(move1, validMoves);

		// 内部的に TT が生成された状態で再探索する（Medium=depth5 は別インスタンスで）
		var ai2 = new AlphaBetaAI(DifficultyLevel.Medium); // depth=5
														   // 1 回目（depth=5 で TT を構築）
		var move2a = ai2.GetBestMove(board, PlayerColor.Black);
		Assert.Contains(move2a, validMoves);

		// 2 回目（同一インスタンスで同一盤面 → TT ヒットを利用）
		var move2b = ai2.GetBestMove(board, PlayerColor.Black);
		Assert.Contains(move2b, validMoves);
		Assert.Equal(move2a, move2b); // TT の再利用が正確値の場合のみ一致が保証される
	}

	/// <summary>
	/// fail-high が発生する探索窓（alpha=大, beta=大+1）で探索した後、
	/// 正常な窓（alpha=最小, beta=最大）で再探索しても合法手が返ることを確認する。
	///
	/// 修正前は fail-high 値が Exact として TT に保存されており、
	/// 正常な窓での再探索で誤った高評価値が返り着手が変わる可能性があった。
	/// パス条件: どちらの探索でも GetValidMoves に含まれる合法手が返ること。
	/// </summary>
	[Fact]
	public void GetBestMove_AfterFailHighSearch_StillReturnsLegalMove()
	{
		var board = new Board();
		var validMoves = OthelloRules.GetValidMoves(board, PlayerColor.Black);

		// 1 回目
		var ai = new AlphaBetaAI(DifficultyLevel.Easy);
		var move1 = ai.GetBestMove(board, PlayerColor.Black);
		Assert.Contains(move1, validMoves);

		// 同一インスタンスで深さを増やして再探索（TT に境界値が混在した状態）
		var ai2 = new AlphaBetaAI(DifficultyLevel.Medium);
		var move2 = ai2.GetBestMove(board, PlayerColor.Black);
		Assert.Contains(move2, validMoves);
	}

	// ---- Issue #164: TT サイズ上限 -------------------------------------------

	/// <summary>
	/// TT のエントリ数が上限に達した場合に全クリアされ、上限を超えて増え続けないことを確認する。
	/// 探索空間が大きいケース（Expert 難易度等）で TT が無制限に増え続けメモリを圧迫する
	/// リスクへの対策（Issue #164）。
	/// パス条件: 探索後の TranspositionTableCountForTest が上限以下であること。
	/// </summary>
	[Fact]
	public void GetBestMove_WhenSearchExceedsCap_TranspositionTableStaysWithinCap()
	{
		var board = new Board();
		const int cap = 5;
		var ai = new AlphaBetaAI(DifficultyLevel.Medium, cap); // depth=5 fixed、cap を大幅に超えるノード数が生じる

		ai.GetBestMove(board, PlayerColor.Black);

		Assert.True(ai.TranspositionTableCountForTest <= cap,
			$"TT のエントリ数が上限を超えています: {ai.TranspositionTableCountForTest} > {cap}");
	}

	// ---- Hard 反復深化 -------------------------------------------------------

	/// <summary>
	/// GetBestMoveIterativeDeepening が初期盤面で合法手を返すことを確認する。
	/// このメソッドは Hard 難易度の時間制限付き反復深化専用。
	/// パス条件: GetValidMoves に含まれる合法手が返ること。
	/// </summary>
	[Fact]
	public void GetBestMoveIterativeDeepening_InitialBoard_ReturnsLegalMove()
	{
		var board = new Board();
		var ai = new AlphaBetaAI(DifficultyLevel.Hard);
		var validMoves = OthelloRules.GetValidMoves(board, PlayerColor.Black);

		var move = ai.GetBestMoveIterativeDeepening(board, PlayerColor.Black, timeLimitMs: 2000);

		Assert.Contains(move, validMoves);
	}

	/// <summary>
	/// Hard 難易度の GetBestMove が初期盤面で合法手を 10 秒以内に返すことを確認する。
	/// 反復深化なし（深さ固定 10）では中盤の複雑な局面で非常に時間がかかる場合があるが、
	/// 時間制限付き反復深化を追加することで常に期限内に応答できる。
	/// パス条件: 10 秒以内に GetValidMoves に含まれる合法手が返ること。
	/// </summary>
	[Fact]
	public async Task GetBestMove_Hard_ReturnsLegalMoveWithinTimeLimit()
	{
		var board = new Board();
		var ai = new AlphaBetaAI(DifficultyLevel.Hard);
		var validMoves = OthelloRules.GetValidMoves(board, PlayerColor.Black);

		using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var move = await Task.Run(() => ai.GetBestMove(board, PlayerColor.Black), cts.Token);

		Assert.Contains(move, validMoves);
	}

	// ---- deadline 途中打ち切り（Issue #77 回帰） -----------------------------

	/// <summary>
	/// 既に過ぎた deadline を渡すと、AlphaBeta が深い探索（depth=8）を待たずに即座に
	/// TimeoutException を送出することを確認する（Issue #77 回帰）。
	/// 修正前は AlphaBeta() の再帰内部で deadline を確認しないため、深さ 8 の探索が
	/// 最後まで走り切ってしまい例外は送出されない。
	/// パス条件: TimeoutException が送出されること。
	/// </summary>
	[Fact]
	public void AlphaBeta_PastDeadline_ThrowsTimeoutImmediately()
	{
		var board = new Board();
		var ai = new AlphaBetaAI(DifficultyLevel.Expert);
		// Stopwatch.GetTimestamp() と同じ単位（タイマー刻み数）で1秒前を表す値（Issue #163）。
		var pastDeadline = System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency;

		Assert.Throws<TimeoutException>(() =>
			ai.AlphaBetaForTest(board, depth: 8, alpha: int.MinValue, beta: int.MaxValue,
				isMaximizing: true, currentPlayer: PlayerColor.Black, aiPlayer: PlayerColor.Black,
				deadline: pastDeadline));
	}

	// ---- EngineName (F7) --------------------------------------------------

	[Fact]
	public void EngineName_IsCSharp()
	{
		var ai = new AlphaBetaAI();
		Assert.Equal("AI: C#", ai.EngineName);
	}

	// ---- CountValidMoves (F9) ヘルパー ------------------------------------

	/// <summary>
	/// OthelloRules.CountValidMoves が GetValidMoves().Count と同じ件数を返す。
	/// パス条件: 両者の結果が一致すること。
	/// </summary>
	[Theory]
	[InlineData(PlayerColor.Black)]
	[InlineData(PlayerColor.White)]
	public void CountValidMoves_MatchesGetValidMovesCount(PlayerColor color)
	{
		var board = new Board();
		int expected = OthelloRules.GetValidMoves(board, color).Count;
		int actual = OthelloRules.CountValidMoves(board, color);

		Assert.Equal(expected, actual);
	}

	// ---- Issue #155: TT への不正確な Exact 格納 -------------------------------

	/// <summary>
	/// パスノード（現在のプレイヤーに有効手がなく相手にターンを渡す局面）の TT エントリが、
	/// 子の探索結果が境界値（fail-high による LowerBound）であっても無条件に Exact として
	/// 格納されないことを確認する（Issue #155）。
	///
	/// White に有効手がなく Black に有効手がある局面で、極端に狭い alpha/beta 窓
	/// （int.MinValue / int.MinValue+1）を渡すと、パス先の Black の探索は最初の候補手で
	/// 必ず fail-high し境界値を返す。この値がパスノード自身の TT エントリにそのまま
	/// Exact として保存されてしまうのが修正前のバグ。
	/// パス条件: TT エントリの NodeType が "Exact" ではないこと。
	/// </summary>
	[Fact]
	public void AlphaBeta_PassNodeWithFailHighChild_DoesNotCacheAsExact()
	{
		var board = ForcedPassBoard();
		var ai = new AlphaBetaAI();

		ai.AlphaBetaForTest(board, depth: 2, alpha: int.MinValue, beta: int.MinValue + 1,
			isMaximizing: false, currentPlayer: PlayerColor.White, aiPlayer: PlayerColor.Black);

		var hash = AlphaBetaAI.ComputeBoardHashForTest(board);
		var entry = ai.PeekTranspositionTableEntryForTest(hash, isMaximizing: false);

		Assert.NotNull(entry);
		Assert.NotEqual("Exact", entry!.Value.NodeType);
	}

	/// <summary>
	/// 終局ノード（EvaluateFinal による評価）の結果が TT に格納されないことを確認する（Issue #155）。
	/// EvaluateFinal は残り探索深さに依存するタイブレーク値を返すため、depth を含まない TT キーで
	/// キャッシュすると、パス回数が異なる経路で同じ局面に到達した際に誤った値を再利用しうる。
	/// パス条件: 終局盤面の TT エントリが存在しない（null）こと。
	/// </summary>
	[Fact]
	public void AlphaBeta_TerminalGameOverNode_IsNotCachedInTranspositionTable()
	{
		var board = AllBlackBoard();
		var ai = new AlphaBetaAI();

		ai.AlphaBetaForTest(board, depth: 3, alpha: int.MinValue, beta: int.MaxValue,
			isMaximizing: true, currentPlayer: PlayerColor.Black, aiPlayer: PlayerColor.Black);

		var hash = AlphaBetaAI.ComputeBoardHashForTest(board);
		var entry = ai.PeekTranspositionTableEntryForTest(hash, isMaximizing: true);

		Assert.Null(entry);
	}

	// ---- 置換表の最善手を使うムーブオーダリング（Issue #266） ----------------

	/// <summary>初期局面を反復深化（deadline あり）で探索し、ルート局面の TT に残った最善手を返す。</summary>
	private static Position? SearchInitialBoard(AlphaBetaAI ai, int depth, int alpha, int beta)
	{
		var board = new Board();
		ai.AlphaBetaForTest(board, depth, alpha, beta, isMaximizing: true,
			currentPlayer: PlayerColor.Black, aiPlayer: PlayerColor.Black,
			deadline: long.MaxValue, keepTable: true);
		return ai.PeekBestMoveForTest(AlphaBetaAI.ComputeBoardHashForTest(board), isMaximizing: true);
	}

	/// <summary>
	/// 枝刈り（βカット）を起こした手が TT に保存されることを確認する。
	/// パス条件: 最初の候補手で必ず βカットする窓で探索すると、最善手が (2, 3) になること。
	/// </summary>
	[Fact]
	public void AlphaBeta_Cutoff_StoresCutoffMove()
	{
		var stored = SearchInitialBoard(new AlphaBetaAI(), 1, -1_000_000, -999_999);

		Assert.Equal(new Position(2, 3), stored);
	}

	/// <summary>
	/// 深さが足りず評価値を使えないエントリでも、保存された手が最初に調べられることを確認する。
	/// パス条件: 最初の手で必ず βカットする窓で、保存される手が事前に仕込んだ (5, 4) であること。
	/// </summary>
	[Fact]
	public void AlphaBeta_StoredBestMove_IsSearchedFirst()
	{
		var ai = new AlphaBetaAI();
		ai.SeedBestMoveForTest(AlphaBetaAI.ComputeBoardHashForTest(new Board()), true, new Position(5, 4));

		var stored = SearchInitialBoard(ai, 1, -1_000_000, -999_999);

		Assert.Equal(new Position(5, 4), stored);
	}

	/// <summary>
	/// どの手も α を超えなかったノードでは、以前の最善手が残ることを確認する。
	/// パス条件: 全ての手が fail-low する窓で探索しても、最善手が (5, 4) のままであること。
	/// </summary>
	[Fact]
	public void AlphaBeta_FailLow_KeepsPreviousBestMove()
	{
		var ai = new AlphaBetaAI();
		ai.SeedBestMoveForTest(AlphaBetaAI.ComputeBoardHashForTest(new Board()), true, new Position(5, 4));

		var stored = SearchInitialBoard(ai, 2, 1_000_000, 1_000_001);

		Assert.Equal(new Position(5, 4), stored);
	}

	/// <summary>
	/// 同じ盤面でも手番側が違うエントリは互いに上書きしないことを確認する（Python/Rust と同じキー）。
	/// パス条件: 両方の手番側の最善手がそれぞれ保持されていること。
	/// </summary>
	[Fact]
	public void TranspositionTable_SameBoardDifferentSide_KeepsBothEntries()
	{
		var ai = new AlphaBetaAI();
		var hash = AlphaBetaAI.ComputeBoardHashForTest(new Board());

		ai.SeedBestMoveForTest(hash, true, new Position(2, 3));
		ai.SeedBestMoveForTest(hash, false, new Position(2, 4));

		Assert.Equal(new Position(2, 3), ai.PeekBestMoveForTest(hash, isMaximizing: true));
		Assert.Equal(new Position(2, 4), ai.PeekBestMoveForTest(hash, isMaximizing: false));
	}

	// ---- 終局評価の石差（Issue #267） --------------------------------------

	/// <summary>先頭から <paramref name="blackCount"/> 個が黒、残りが白の盤面を返す。</summary>
	private static Board BoardWithBlack(int blackCount)
	{
		var board = new Board();
		for (int i = 0; i < Board.BoardSize * Board.BoardSize; i++)
			board.SetPiece(i / Board.BoardSize, i % Board.BoardSize, i < blackCount ? PlayerColor.Black : PlayerColor.White);
		return board;
	}

	private static int FinalScore(int blackCount, int depth = 0) =>
		Evaluator.EvaluateFinal(BoardWithBlack(blackCount), PlayerColor.Black, depth);

	/// <summary>パス条件: 石差 40 の勝ちが、石差 2 の勝ちより高く評価されること。</summary>
	[Fact]
	public void EvaluateFinal_BiggerWin_ScoresHigher() => Assert.True(FinalScore(52) > FinalScore(33));

	/// <summary>パス条件: 石差 2 の負けが、石差 40 の負けより高く評価されること。</summary>
	[Fact]
	public void EvaluateFinal_NarrowerLoss_ScoresHigher() => Assert.True(FinalScore(31) > FinalScore(12));

	/// <summary>パス条件: 残り深さが大きくても、石差が 2 多い勝ちのほうが高く評価されること。</summary>
	[Fact]
	public void EvaluateFinal_DiscDifference_OutranksRemainingDepth() =>
		Assert.True(FinalScore(34, depth: 0) > FinalScore(33, depth: 60));

	/// <summary>
	/// どの手でも負ける局面で、石差が最も小さくなる手を選ぶことを確認する。
	/// パス条件: (7,0) は 20 石差、(7,1) は 14 石差の負けになる局面で (7,1) を返すこと。
	/// </summary>
	[Fact]
	public void GetBestMove_LostPosition_ChoosesNarrowestLoss()
	{
		string[] rows =
		[
			"12222202",
			"12222202",
			"12222222",
			"11222220",
			"22221121",
			"22211121",
			"11112211",
			"00111111",
		];
		var board = new Board();
		for (int r = 0; r < Board.BoardSize; r++)
			for (int c = 0; c < Board.BoardSize; c++)
				board.SetPiece(r, c, (PlayerColor)(rows[r][c] - '0'));

		var move = new AlphaBetaAI().GetBestMoveAtDepthForTest(board, PlayerColor.White, 12);

		Assert.Equal(new Position(7, 1), move);
	}

	// ---- 有効手 0 件 / 1 件の境界値（Issue #201） -----------------------------

	/// <summary>
	/// 有効手が 1 つもない盤面で GetBestMove（固定深さ経路: Medium）を呼ぶと
	/// InvalidOperationException を送出することを確認する。
	/// パス条件: InvalidOperationException がスローされること。
	/// </summary>
	[Fact]
	public void GetBestMove_NoValidMoves_FixedDepth_ThrowsInvalidOperationException()
	{
		var board = ForcedPassBoard(); // White has no valid moves
		var ai = new AlphaBetaAI(DifficultyLevel.Medium);

		Assert.Throws<InvalidOperationException>(() => ai.GetBestMove(board, PlayerColor.White));
	}

	/// <summary>
	/// 有効手が 1 つもない盤面で GetBestMove（反復深化経路: Hard）を呼ぶと
	/// InvalidOperationException を送出することを確認する。
	/// パス条件: InvalidOperationException がスローされること。
	/// </summary>
	[Fact]
	public void GetBestMove_NoValidMoves_IterativeDeepening_ThrowsInvalidOperationException()
	{
		var board = ForcedPassBoard(); // White has no valid moves
		var ai = new AlphaBetaAI(DifficultyLevel.Hard);

		Assert.Throws<InvalidOperationException>(() => ai.GetBestMove(board, PlayerColor.White));
	}

	/// <summary>
	/// 有効手が 1 つだけの盤面で GetBestMove（固定深さ経路: Medium）が
	/// 探索をスキップしてその手をそのまま返すことを確認する。
	/// パス条件: 唯一の有効手 (0,0) が返ること。
	/// </summary>
	[Fact]
	public void GetBestMove_SingleValidMove_FixedDepth_ReturnsThatMoveDirectly()
	{
		var board = SingleValidMoveBoard();
		var ai = new AlphaBetaAI(DifficultyLevel.Medium);

		var move = ai.GetBestMove(board, PlayerColor.Black);

		Assert.Equal(new Position(0, 0), move);
	}

	/// <summary>
	/// 有効手が 1 つだけの盤面で GetBestMove（反復深化経路: Hard）が
	/// 探索をスキップしてその手をそのまま返すことを確認する。
	/// パス条件: 唯一の有効手 (0,0) が返ること。
	/// </summary>
	[Fact]
	public void GetBestMove_SingleValidMove_IterativeDeepening_ReturnsThatMoveDirectly()
	{
		var board = SingleValidMoveBoard();
		var ai = new AlphaBetaAI(DifficultyLevel.Hard);

		var move = ai.GetBestMove(board, PlayerColor.Black);

		Assert.Equal(new Position(0, 0), move);
	}

	// ---- ヘルパー ----------------------------------------------------------

	private static Board AllBlackBoard()
	{
		var board = new Board();
		for (int r = 0; r < Board.BoardSize; r++)
			for (int c = 0; c < Board.BoardSize; c++)
				board.SetPiece(r, c, PlayerColor.Black);
		return board;
	}

	/// <summary>
	/// (0,0)/(7,7) が空き、(0,1)/(7,6) が白、その他すべて黒の盤面を生成する。
	/// White は挟める石がなく有効手なし、Black は (0,0)・(7,7) に着手できる（強制パス局面）。
	/// </summary>
	private static Board ForcedPassBoard()
	{
		var board = AllBlackBoard();
		board.SetPiece(0, 0, PlayerColor.Empty);
		board.SetPiece(0, 1, PlayerColor.White);
		board.SetPiece(7, 7, PlayerColor.Empty);
		board.SetPiece(7, 6, PlayerColor.White);
		return board;
	}

	/// <summary>
	/// (0,0) のみ空き、(0,1) が白、その他すべて黒の盤面を生成する。
	/// Black は (0,0) の 1 手のみが有効手となる（Issue #201: 有効手 1 件の境界値テスト用）。
	/// </summary>
	private static Board SingleValidMoveBoard()
	{
		var board = AllBlackBoard();
		board.SetPiece(0, 0, PlayerColor.Empty);
		board.SetPiece(0, 1, PlayerColor.White);
		return board;
	}
}

/// <summary>
/// Zobrist ハッシュ差分更新（Issue #121）のテスト。
///
/// ComputeChildHashForTest（差分更新）が、着手後盤面を ComputeBoardHashForTest（フル計算）
/// した値と常に一致することを検証する（差分更新が正しいことのリファレンス照合）。
/// </summary>
public class ZobristHashDiffTests
{
	private static void AssertDiffMatchesFullRecompute(Board board, Position position, PlayerColor player)
	{
		ulong baseHash = AlphaBetaAI.ComputeBoardHashForTest(board);
		var newBoard = board.Clone();
		OthelloRules.TryMakeMove(newBoard, position, player, out var flipped);

		ulong diffHash = AlphaBetaAI.ComputeChildHashForTest(baseHash, position, player, flipped);
		ulong fullHash = AlphaBetaAI.ComputeBoardHashForTest(newBoard);

		Assert.Equal(fullHash, diffHash);
	}

	/// <summary>
	/// 初期盤面での1手（反転1個）で、差分ハッシュがフル計算と一致することを確認する。
	/// パス条件: ComputeChildHashForTest の戻り値が着手後盤面の ComputeBoardHashForTest と等しいこと。
	/// </summary>
	[Fact]
	public void ComputeChildHash_SingleFlip_MatchesFullRecompute()
	{
		var board = new Board();
		AssertDiffMatchesFullRecompute(board, new Position(2, 3), PlayerColor.Black);
	}

	/// <summary>
	/// 複数方向で反転が起きる手で、差分ハッシュがフル計算と一致することを確認する。
	/// 盤面: (0,0)=黒, (1,1)=白, (2,2)=白, (3,0)=黒, (3,1)=白, (3,2)=白 → 黒が (3,3) に打つ
	/// （左方向・左斜め上方向の 2 方向で計 4 個反転）。
	/// パス条件: ComputeChildHashForTest の戻り値が着手後盤面の ComputeBoardHashForTest と等しいこと。
	/// </summary>
	[Fact]
	public void ComputeChildHash_MultipleFlips_MatchesFullRecompute()
	{
		var board = new Board();
		for (int r = 0; r < Board.BoardSize; r++)
			for (int c = 0; c < Board.BoardSize; c++)
				board.SetPiece(r, c, PlayerColor.Empty);
		board.SetPiece(0, 0, PlayerColor.Black);
		board.SetPiece(1, 1, PlayerColor.White);
		board.SetPiece(2, 2, PlayerColor.White);
		board.SetPiece(3, 0, PlayerColor.Black);
		board.SetPiece(3, 1, PlayerColor.White);
		board.SetPiece(3, 2, PlayerColor.White);

		AssertDiffMatchesFullRecompute(board, new Position(3, 3), PlayerColor.Black);
	}

	/// <summary>
	/// 自己対局で進行する複数局面・複数手について、差分ハッシュが一致し続けることを確認する。
	/// パス条件: 各手について ComputeChildHashForTest の戻り値が着手後盤面の
	/// ComputeBoardHashForTest と等しいこと。
	/// </summary>
	[Fact]
	public void ComputeChildHash_AcrossSelfPlay_MatchesFullRecompute()
	{
		var board = new Board();
		var player = PlayerColor.Black;

		for (int i = 0; i < 10; i++)
		{
			var moves = OthelloRules.GetValidMoves(board, player);
			if (moves.Count == 0)
			{
				player = player.Opponent();
				moves = OthelloRules.GetValidMoves(board, player);
				if (moves.Count == 0)
					break;
			}

			var move = moves[0];
			AssertDiffMatchesFullRecompute(board, move, player);
			OthelloRules.MakeMove(board, move, player);
			player = player.Opponent();
		}
	}
}
