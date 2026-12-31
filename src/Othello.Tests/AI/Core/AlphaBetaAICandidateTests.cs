namespace Technopro.Othello.Tests.AI.Core;

using System.Text.Json;
using Technopro.Othello.Core.AI;
using Technopro.Othello.Core.Models;
using Technopro.Othello.Core.Rules;

/// <summary>
/// 評価値が近い手の候補一覧とランダム選択のテスト（Issue #268）。
/// </summary>
public class AlphaBetaAICandidateTests
{
	private sealed record CandidateRecord(int[][] Board, int Player, int Depth, int Margin, int[][] Candidates);

	/// <summary>
	/// C# の候補一覧が Python の golden データと一致することを確認する。
	/// パス条件: 全レコードで候補の内容と順序が一致し、検証件数が 1 件以上であること。
	/// </summary>
	[Fact]
	public void GetCandidateMoves_MatchGoldenData()
	{
		string path = Path.Combine(AppContext.BaseDirectory, "test_data", "candidates_golden.json");
		var records = JsonSerializer.Deserialize<List<CandidateRecord>>(
			File.ReadAllText(path), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
		Assert.NotEmpty(records);
		var ai = new AlphaBetaAI();

		foreach (var record in records)
		{
			var board = new Board();
			for (int r = 0; r < Board.BoardSize; r++)
				for (int c = 0; c < Board.BoardSize; c++)
					board.SetPiece(r, c, (PlayerColor)record.Board[r][c]);

			var actual = ai.GetCandidateMovesForTest(board, (PlayerColor)record.Player, record.Depth, record.Margin);

			Assert.Equal(record.Candidates.Select(m => new Position(m[0], m[1])), actual);
		}
	}

	/// <summary>
	/// 乱数を指定した低難易度の AI が、候補の中から手を選び分けることを確認する。
	/// パス条件: 繰り返し呼ぶと 2 種類以上の手が返り、すべて候補に含まれること。
	/// </summary>
	[Fact]
	public void GetBestMove_WithRandom_ChoosesAmongCandidates()
	{
		// 初期盤面の黒の 4 手は対称で同点になるため、必ず複数の候補がある
		var board = new Board();
		var ai = new AlphaBetaAI(DifficultyLevel.Beginner, new Random(0));
		var candidates = ai.GetCandidateMovesForTest(board, PlayerColor.Black, 1, 10);

		var moves = Enumerable.Range(0, 30).Select(_ => ai.GetBestMove(board, PlayerColor.Black)).ToHashSet();

		Assert.True(moves.Count > 1);
		Assert.Subset(candidates.ToHashSet(), moves);
	}

	/// <summary>
	/// 乱数を指定しない AI（ヒント表示で使う）は、同じ局面で常に同じ手を返すことを確認する。
	/// パス条件: 繰り返し呼んでも手が 1 種類であること。
	/// </summary>
	[Fact]
	public void GetBestMove_WithoutRandom_IsDeterministic()
	{
		var board = new Board();
		var ai = new AlphaBetaAI(DifficultyLevel.Beginner);

		var moves = Enumerable.Range(0, 30).Select(_ => ai.GetBestMove(board, PlayerColor.Black)).ToHashSet();

		Assert.Single(moves);
	}

	/// <summary>
	/// ランダム選択の閾値が低〜中難易度にだけ設定されることを確認する。
	/// パス条件: Beginner / Easy / Medium は 10、Hard / Expert は null。
	/// </summary>
	[Theory]
	[InlineData(DifficultyLevel.Beginner, 10)]
	[InlineData(DifficultyLevel.Easy, 10)]
	[InlineData(DifficultyLevel.Medium, 10)]
	[InlineData(DifficultyLevel.Hard, null)]
	[InlineData(DifficultyLevel.Expert, null)]
	public void GetRandomMargin_ReturnsMarginOnlyForLowerDifficulties(DifficultyLevel difficulty, int? expected)
	{
		Assert.Equal(expected, difficulty.GetRandomMargin());
	}

	/// <summary>
	/// Python へ送る要求に、難易度の閾値が random_margin として含まれることを確認する。
	/// パス条件: Easy は 10、Hard は null になること。
	/// </summary>
	[Theory]
	[InlineData(DifficultyLevel.Easy, "10")]
	[InlineData(DifficultyLevel.Hard, "")]
	public void BuildRequestJson_IncludesRandomMargin(DifficultyLevel difficulty, string expected)
	{
		string json = PythonSubprocessAI.BuildRequestJson(difficulty, new Board(), PlayerColor.Black);

		using var doc = JsonDocument.Parse(json);
		Assert.Equal(expected, doc.RootElement.GetProperty("random_margin").ToString());
	}
}
