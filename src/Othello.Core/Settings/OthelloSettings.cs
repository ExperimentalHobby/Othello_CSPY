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

	// Core は AI 層を参照しないため、難易度などは UI の ComboBox と同じ 0 始まりの番号で持つ

	/// <summary>難易度の既定値（ノーマル）。</summary>
	public const int DefaultDifficultyIndex = 2;

	/// <summary>難易度の番号の最大値（エキスパート）。</summary>
	public const int MaxDifficultyIndex = 4;

	/// <summary>自動再生速度の既定値（1000ms）。</summary>
	public const int DefaultCpuVsCpuDelayIndex = 1;

	/// <summary>自動再生速度の番号の最大値（3000ms）。</summary>
	public const int MaxCpuVsCpuDelayIndex = 3;

	/// <summary>人間 vs CPU の難易度（0=ビギナー〜4=エキスパート）。</summary>
	public int DifficultyIndex { get; set; } = DefaultDifficultyIndex;

	/// <summary>人間の色（0=黒, 1=白）。</summary>
	public int HumanColorIndex { get; set; }

	/// <summary>ヒントを表示するかどうか。</summary>
	public bool IsHintEnabled { get; set; }

	/// <summary>対戦モード（0=人間 vs CPU, 1=CPU vs CPU）。</summary>
	public int GameModeIndex { get; set; }

	/// <summary>CPU vs CPU の黒の難易度。</summary>
	public int BlackDifficultyIndex { get; set; } = DefaultDifficultyIndex;

	/// <summary>CPU vs CPU の白の難易度。</summary>
	public int WhiteDifficultyIndex { get; set; } = DefaultDifficultyIndex;

	/// <summary>CPU vs CPU の自動再生速度（0=500ms, 1=1000ms, 2=2000ms, 3=3000ms）。</summary>
	public int CpuVsCpuDelayIndex { get; set; } = DefaultCpuVsCpuDelayIndex;
}
