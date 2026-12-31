namespace Technopro.Othello.Tests.ViewModels;

using Technopro.Othello.Core.AI;
using Technopro.Othello.Core.Models;
using Technopro.Othello.Core.Rules;
using Technopro.Othello.Core.Settings;
using Technopro.Othello.Tests.Helpers;
using Technopro.Othello.ViewModels;

/// <summary>
/// GameViewModel の設定（難易度・色・ヒント・対戦モード・再生速度）の保存と復元のテスト（Issue #271）。
/// </summary>
public class SettingsPersistenceTests : IDisposable
{
	private sealed class FakeAI : IAIStrategy
	{
		public DifficultyLevel Difficulty { get; }
		public string EngineName => "AI: Fake";
		public FakeAI(DifficultyLevel d) => Difficulty = d;
		public Position GetBestMove(Board board, PlayerColor playerColor)
			=> OthelloRules.GetValidMoves(board, playerColor)[0];
	}

	private readonly string _path = TestEnvironmentIsolation.NewSettingsFilePath();

	public void Dispose() => File.Delete(_path);

	private GameViewModel MakeVm() =>
		new(d => new FakeAI(d), startDeferred: true, settingsFilePath: _path, cpuVsCpuAiFactory: d => new FakeAI(d));

	/// <summary>
	/// 値を変えた後に ViewModel を作り直すと、同じ値で復元されることを確認する。
	/// パス条件: すべての項目が変更後の値と等しいこと。
	/// </summary>
	[Fact]
	public void ChangedOptions_AreRestoredInNewInstance()
	{
		using (var vm = MakeVm())
		{
			vm.DifficultyIndex = 4;
			vm.HumanColorIndex = 1;
			vm.IsHintEnabled = true;
			vm.BlackDifficultyIndex = 0;
			vm.WhiteDifficultyIndex = 3;
			vm.CpuVsCpuDelayIndex = 3;
			vm.GameModeIndex = 1;
		}

		using var restored = MakeVm();

		Assert.Equal((4, 1, true, 1, 0, 3, 3),
			(restored.DifficultyIndex, restored.HumanColorIndex, restored.IsHintEnabled, restored.GameModeIndex,
				restored.BlackDifficultyIndex, restored.WhiteDifficultyIndex, restored.CpuVsCpuDelayIndex));
		Assert.Equal(3000, restored.CpuVsCpuDelayMs);
	}

	/// <summary>
	/// 制限時間を切り替えて保存しても、他の設定が消えないことを確認する。
	/// パス条件: 作り直した後も難易度 4 かつ色 1 であること。
	/// </summary>
	[Fact]
	public void ToggleTimeLimit_KeepsOtherOptions()
	{
		using (var vm = MakeVm())
		{
			vm.DifficultyIndex = 4;
			vm.HumanColorIndex = 1;
			vm.IsTimeLimitEnabled = true;
		}

		using var restored = MakeVm();

		Assert.Equal((4, 1, true), (restored.DifficultyIndex, restored.HumanColorIndex, restored.IsTimeLimitEnabled));
	}

	/// <summary>
	/// ヒント ON の設定で起動すると、ゲーム開始時にヒントが表示されることを確認する。
	/// パス条件: いずれかのマスの IsHint が true になること。
	/// </summary>
	[Fact]
	public async Task StartNewGame_WithRestoredHint_ShowsHint()
	{
		OthelloSettingsManager.Save(new OthelloSettings { IsHintEnabled = true }, _path);
		using var vm = MakeVm();

		vm.StartNewGame();

		await TestWait.UntilAsync(() => vm.BoardSquares.Any(s => s.IsHint), "ヒントが表示されませんでした");
	}

	/// <summary>
	/// CPU vs CPU の設定が保存された状態で、同期開始するコンストラクタを使えることを確認する。
	/// パス条件: 例外が出ず、開始ボタン待ち（IsPaused）の CPU vs CPU になること。
	/// </summary>
	[Fact]
	public void Constructor_WithRestoredCpuVsCpu_StartsPaused()
	{
		OthelloSettingsManager.Save(new OthelloSettings { GameModeIndex = 1 }, _path);

		using var vm = new GameViewModel(d => new FakeAI(d), settingsFilePath: _path, cpuVsCpuAiFactory: d => new FakeAI(d));

		Assert.True(vm.IsCpuVsCpu);
		Assert.True(vm.IsPaused);
	}
}
