namespace Technopro.Othello.Core.Settings;

/// <summary>
/// アプリケーション設定を保持するモデル。
/// OthelloSettingsManager で JSON ファイルに永続化される。
/// </summary>
public class OthelloSettings
{
	/// <summary>制限時間のデフォルト値（秒）。</summary>
	public const int DefaultTimeLimitSeconds = 30;

	/// <summary>制限時間の下限（秒）。</summary>
	public const int MinTimeLimitSeconds = 1;

	/// <summary>制限時間の上限（秒）。</summary>
	public const int MaxTimeLimitSeconds = 3600;

	/// <summary>人間プレイヤーの 1 手あたりの制限時間（秒）。</summary>
	public int TimeLimitSeconds { get; set; } = DefaultTimeLimitSeconds;

	/// <summary>制限時間モードが有効かどうか。AI の思考時間（難易度で決まる）とは独立したユーザーの選択。</summary>
	public bool IsTimeLimitEnabled { get; set; }
}
