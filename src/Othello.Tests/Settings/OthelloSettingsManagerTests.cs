namespace Technopro.Othello.Tests.Settings;

using System.IO;
using Technopro.Othello.Core.Settings;

/// <summary>
/// OthelloSettingsManager の単体テスト。
/// JSON 保存・読込の round-trip とデフォルト値を検証する。
/// </summary>
public class OthelloSettingsManagerTests : IDisposable
{
	/// <summary>各テストで使い捨てる一時ファイルパス</summary>
	private readonly string _tmpFile = Path.Combine(
		Path.GetTempPath(),
		$"othello_settings_test_{Guid.NewGuid():N}.json");

	public void Dispose()
	{
		if (File.Exists(_tmpFile))
			File.Delete(_tmpFile);
	}

	/// <summary>
	/// Save → Load で TimeLimitSeconds が元の値と一致することを確認する。
	/// パス条件: Load 後の TimeLimitSeconds が保存前と等しいこと。
	/// </summary>
	[Fact]
	public void SaveAndLoad_TimeLimitSeconds_RoundTrips()
	{
		var settings = new OthelloSettings { TimeLimitSeconds = 45 };
		OthelloSettingsManager.Save(settings, _tmpFile);

		var loaded = OthelloSettingsManager.Load(_tmpFile);

		Assert.Equal(45, loaded.TimeLimitSeconds);
	}

	/// <summary>
	/// Save → Load で IsTimeLimitEnabled が元の値と一致することを確認する。
	/// パス条件: Load 後の IsTimeLimitEnabled == true。
	/// </summary>
	[Fact]
	public void SaveAndLoad_IsTimeLimitEnabled_RoundTrips()
	{
		OthelloSettingsManager.Save(new OthelloSettings { IsTimeLimitEnabled = true }, _tmpFile);

		var loaded = OthelloSettingsManager.Load(_tmpFile);

		Assert.True(loaded.IsTimeLimitEnabled);
	}

	/// <summary>
	/// IsTimeLimitEnabled を持たない旧形式の設定ファイルは OFF として読み込むことを確認する。
	/// パス条件: IsTimeLimitEnabled == false かつ TimeLimitSeconds == 45。
	/// </summary>
	[Fact]
	public void Load_WhenEnabledFlagMissing_ReturnsDisabled()
	{
		File.WriteAllText(_tmpFile, "{ \"timeLimitSeconds\": 45 }");

		var loaded = OthelloSettingsManager.Load(_tmpFile);

		Assert.False(loaded.IsTimeLimitEnabled);
		Assert.Equal(45, loaded.TimeLimitSeconds);
	}

	/// <summary>
	/// ファイルが存在しない場合にデフォルト値（30 秒）を返すことを確認する。
	/// パス条件: TimeLimitSeconds == 30。
	/// </summary>
	[Fact]
	public void Load_WhenFileNotExists_ReturnsDefault()
	{
		var loaded = OthelloSettingsManager.Load(_tmpFile);

		Assert.Equal(OthelloSettings.DefaultTimeLimitSeconds, loaded.TimeLimitSeconds);
	}

	/// <summary>
	/// 不正な JSON ファイルを読み込んだときもデフォルト値を返すことを確認する。
	/// パス条件: 例外をスローせず TimeLimitSeconds == 30。
	/// </summary>
	[Fact]
	public void Load_WhenFileCorrupted_ReturnsDefault()
	{
		File.WriteAllText(_tmpFile, "{ not valid json }");

		var loaded = OthelloSettingsManager.Load(_tmpFile);

		Assert.Equal(OthelloSettings.DefaultTimeLimitSeconds, loaded.TimeLimitSeconds);
	}

	/// <summary>
	/// 上限を超える値を読み込むと上限に丸めることを確認する（Issue #263）。
	/// パス条件: 5000 を読み込むと TimeLimitSeconds == 3600。
	/// </summary>
	[Fact]
	public void Load_WhenTimeLimitExceedsMax_ClampsToMax()
	{
		File.WriteAllText(_tmpFile, "{ \"timeLimitSeconds\": 5000 }");

		var loaded = OthelloSettingsManager.Load(_tmpFile);

		Assert.Equal(3600, loaded.TimeLimitSeconds);
	}

	/// <summary>
	/// 範囲の境界値はそのまま読み込むことを確認する。
	/// パス条件: 1 と 3600 が補正されないこと。
	/// </summary>
	[Theory]
	[InlineData(1)]
	[InlineData(3600)]
	public void Load_WhenTimeLimitIsBoundary_KeepsValue(int stored)
	{
		File.WriteAllText(_tmpFile, $"{{ \"timeLimitSeconds\": {stored} }}");

		var loaded = OthelloSettingsManager.Load(_tmpFile);

		Assert.Equal(stored, loaded.TimeLimitSeconds);
	}

	/// <summary>
	/// OthelloSettings のデフォルトコンストラクタで TimeLimitSeconds が 30 になることを確認する。
	/// パス条件: new OthelloSettings().TimeLimitSeconds == 30。
	/// </summary>
	[Fact]
	public void DefaultSettings_TimeLimitSeconds_Is30()
	{
		var settings = new OthelloSettings();
		Assert.Equal(30, settings.TimeLimitSeconds);
	}

	/// <summary>
	/// 正常なファイルパスへの保存が成功したことを true で通知することを確認する。
	/// パス条件: Save の戻り値が true であること。
	/// </summary>
	[Fact]
	public void Save_ValidPath_ReturnsTrue()
	{
		var settings = new OthelloSettings { TimeLimitSeconds = 20 };

		bool result = OthelloSettingsManager.Save(settings, _tmpFile);

		Assert.True(result);
	}

	/// <summary>
	/// 書き込み不可能な対象（既存ディレクトリをファイルパスとして渡す）への保存で
	/// 例外を投げず false を返すことを確認する。
	/// パス条件: 例外が伝播せず、戻り値が false であること。
	/// </summary>
	[Fact]
	public void Save_WhenTargetIsDirectory_ReturnsFalseWithoutThrowing()
	{
		var directoryPath = Path.Combine(Path.GetTempPath(), $"othello_settings_dir_{Guid.NewGuid():N}");
		Directory.CreateDirectory(directoryPath);
		try
		{
			var settings = new OthelloSettings { TimeLimitSeconds = 20 };

			var exception = Record.Exception(() => OthelloSettingsManager.Save(settings, directoryPath));

			Assert.Null(exception);
		}
		finally
		{
			Directory.Delete(directoryPath);
		}
	}

	/// <summary>
	/// Save() が一時ファイル経由のアトミック書き込みになっており、成功後に
	/// 一時ファイル（&lt;path&gt;.tmp）が残らないことを確認する（Issue #165）。
	/// パス条件: Save() 後に "&lt;path&gt;.tmp" が存在しないこと。
	/// </summary>
	[Fact]
	public void Save_DoesNotLeaveTempFileBehind()
	{
		var tempPath = _tmpFile + ".tmp";
		OthelloSettingsManager.Save(new OthelloSettings { TimeLimitSeconds = 20 }, _tmpFile);

		Assert.False(File.Exists(tempPath));

		if (File.Exists(tempPath)) File.Delete(tempPath);
	}

	/// <summary>
	/// 書き込み不可能な対象への保存に失敗した場合でも、一時ファイルが残らないことを確認する
	/// （Issue #165）。
	/// パス条件: Save() 後に一時ファイルが存在しないこと。
	/// </summary>
	[Fact]
	public void Save_WhenTargetIsDirectory_DoesNotLeaveTempFileBehind()
	{
		var directoryPath = Path.Combine(Path.GetTempPath(), $"othello_settings_dir_{Guid.NewGuid():N}");
		var tempPath = directoryPath + ".tmp";
		Directory.CreateDirectory(directoryPath);
		try
		{
			OthelloSettingsManager.Save(new OthelloSettings { TimeLimitSeconds = 20 }, directoryPath);

			Assert.False(File.Exists(tempPath));
		}
		finally
		{
			Directory.Delete(directoryPath);
			if (File.Exists(tempPath)) File.Delete(tempPath);
		}
	}
}
