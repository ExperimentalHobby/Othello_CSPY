namespace Technopro.Othello.Tests.ViewModels;

using Technopro.Othello.Core.AI;
using Technopro.Othello.Core.Models;
using Technopro.Othello.Core.Rules;
using Technopro.Othello.Tests.Helpers;
using Technopro.Othello.ViewModels;

/// <summary>
/// CPU の着手に付く定石名の表示（Issue #268）を検証する。
/// </summary>
public class OpeningNameTests
{
	/// <summary>呼ばれるたびに <paramref name="names"/> を順に定石名として返すモック AI。尽きた後は null。</summary>
	private sealed class NamingFakeAI(params string?[] names) : IAIStrategy
	{
		private int _calls;
		public DifficultyLevel Difficulty => DifficultyLevel.Medium;
		public string EngineName => "AI: Naming";
		public string? LastOpeningName { get; private set; }

		public Position GetBestMove(Board board, PlayerColor playerColor)
		{
			int call = _calls++;
			LastOpeningName = call < names.Length ? names[call] : null;
			return OthelloRules.GetValidMoves(board, playerColor)[0];
		}
	}

	/// <summary>人間が 1 手打ち、CPU の応手が終わるまで待つ。</summary>
	private static async Task PlayFirstTurnAsync(GameViewModel vm)
	{
		vm.SquareClickedCommand.Execute(new Position(2, 3));
		await TestWait.UntilAsync(
			() => vm.BlackScore + vm.WhiteScore >= 6 && !vm.IsAIThinking,
			"CPU の応手が完了しませんでした");
	}

	/// <summary>
	/// CPU が定石の手を打つと、定石名と表示文言が更新される。
	/// パス条件: OpeningName が "虎定石"、OpeningDisplay が "定石: 虎定石" になること。
	/// </summary>
	[Fact]
	public async Task AiBookMove_ShowsOpeningName()
	{
		using var vm = new GameViewModel(_ => new NamingFakeAI("虎定石"));

		await PlayFirstTurnAsync(vm);

		Assert.Equal("虎定石", vm.OpeningName);
		Assert.Equal("定石: 虎定石", vm.OpeningDisplay);
	}

	/// <summary>
	/// Undo すると定石名の表示が消える（巻き戻した盤面には当てはまらないため）。
	/// パス条件: 定石名の表示後に Undo すると OpeningName が空文字になること。
	/// </summary>
	[Fact]
	public async Task Undo_ClearsOpeningName()
	{
		using var vm = new GameViewModel(_ => new NamingFakeAI("虎定石"));
		await PlayFirstTurnAsync(vm);

		vm.UndoCommand.Execute(null);

		Assert.Equal("", vm.OpeningName);
	}

	/// <summary>
	/// 新規ゲームを始めると前の対局の定石名が消える。
	/// パス条件: 定石名の表示後に StartNewGame すると OpeningName が空文字になること。
	/// </summary>
	[Fact]
	public async Task NewGame_ClearsOpeningName()
	{
		using var vm = new GameViewModel(_ => new NamingFakeAI("虎定石"));
		await PlayFirstTurnAsync(vm);

		vm.StartNewGame();

		Assert.Equal("", vm.OpeningName);
	}

	/// <summary>
	/// CPU vs CPU でも定石名を表示し、定石を外れた後の手では消さない。
	/// パス条件: 最初の手だけ定石名を返す AI で終局まで進めても OpeningName が "虎定石" のままであること。
	/// </summary>
	[Fact]
	public async Task CpuVsCpu_KeepsOpeningNameAfterLeavingBook()
	{
		var ai = new NamingFakeAI("虎定石");
		using var vm = new GameViewModel(_ => ai, startDeferred: true, cpuVsCpuAiFactory: _ => ai);
		vm.GameMode = GameMode.CpuVsCpu;
		vm.CpuVsCpuDelayMs = 0;
		await vm.StartNewGameAsync();
		vm.PauseCommand.Execute(null);

		await TestWait.UntilAsync(() => !vm.IsGameInProgress, "CPU vs CPU が終局しませんでした");

		Assert.Equal("虎定石", vm.OpeningName);
	}
}
