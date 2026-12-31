namespace Technopro.Othello.Tests.Helpers;

using System.Runtime.CompilerServices;
using Technopro.Othello.Core.Settings;
using Technopro.Othello.Core.Stats;

/// <summary>
/// テストアセンブリのロード時に、統計・設定ファイルの既定保存先を一時ディレクトリへ切り替える（Issue #216）。
/// <c>new GameViewModel(...)</c> が <c>statsRepository</c> / <c>settingsFilePath</c> を省略しても、
/// 開発者の実データ（%LOCALAPPDATA%\OthelloCspy）を読み書きしないようにする。
/// </summary>
internal static class TestEnvironmentIsolation
{
	/// <summary>テストプロセス専用の既定保存先ディレクトリ。</summary>
	internal static string IsolatedDirectory { get; } = Path.Combine(
		Path.GetTempPath(), "OthelloCspyTests", Environment.ProcessId.ToString());

	/// <summary>
	/// テストごとに別の設定ファイルパスを返す。制限時間の切り替えは保存を伴うため、
	/// 切り替えるテストが既定パスを共有すると、他のテストが ON の状態で起動してしまう。
	/// </summary>
	internal static string NewSettingsFilePath() =>
		Path.Combine(IsolatedDirectory, $"settings_{Guid.NewGuid():N}.json");

	/// <summary>テストアセンブリのロード時に一度だけ実行され、既定パスを差し替える。</summary>
	[ModuleInitializer]
	internal static void Initialize()
	{
		StatsRepository.DefaultFilePath = Path.Combine(IsolatedDirectory, "stats.json");
		// 設定は値の変更のたびに保存されるため、パスを省略したテスト同士が影響し合わないよう、
		// 既定パスをディレクトリにして「保存は失敗、読み込みは既定値」にする
		var unwritablePath = Path.Combine(IsolatedDirectory, "settings.json");
		if (File.Exists(unwritablePath))
			File.Delete(unwritablePath);
		Directory.CreateDirectory(unwritablePath);
		OthelloSettingsManager.DefaultFilePath = unwritablePath;
	}
}
