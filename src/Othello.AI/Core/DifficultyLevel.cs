namespace Technopro.Othello.Core.AI;

/// <summary>
/// AI の難易度レベルを表す列挙型。
/// 難易度に応じてアルファベータ探索の深さと計算時間上限が変わる。
/// </summary>
public enum DifficultyLevel
{
	/// <summary>超初級: 探索深さ 1（ほぼ即座）</summary>
	Beginner = 0,
	/// <summary>初級: 探索深さ 2（即座に完了）</summary>
	Easy = 1,
	/// <summary>中級: 探索深さ 5（1〜2 秒程度）</summary>
	Medium = 2,
	/// <summary>上級: 探索深さ 10（最大 8 秒、反復深化 <c>time_ms=8000</c>）</summary>
	Hard = 3,
	/// <summary>超上級: 探索深さ 12（最大 15 秒、反復深化 <c>time_ms=15000</c>）</summary>
	Expert = 4
}

/// <summary>
/// DifficultyLevel 列挙型の拡張メソッドを提供するクラス。
/// </summary>
public static class DifficultyLevelExtensions
{
	/// <summary>
	/// 難易度に応じたアルファベータ探索の最大深さを返す。
	/// Python AI の depth パラメータとして IPC 経由で渡す値でもある。
	/// </summary>
	/// <param name="difficulty">難易度</param>
	/// <returns>探索深さ（Beginner:1, Easy:2, Medium:5, Hard:10, Expert:12）</returns>
	public static int GetSearchDepth(this DifficultyLevel difficulty) => difficulty switch
	{
		DifficultyLevel.Beginner => 1,
		DifficultyLevel.Easy => 2,
		DifficultyLevel.Medium => 5,
		DifficultyLevel.Hard => 10,
		DifficultyLevel.Expert => 12,
		// 想定外の値はデフォルトの中級深さで処理する
		_ => 5
	};

	/// <summary>
	/// Hard/Expert 難易度の場合は反復深化探索の制限時間（ミリ秒）を返す。
	/// Beginner/Easy/Medium は固定深さ探索を使用するため null を返す。
	/// Python IPC の time_ms フィールドに対応する。
	/// </summary>
	public static int? GetTimeLimitMs(this DifficultyLevel difficulty) => difficulty switch
	{
		DifficultyLevel.Hard => 8000,
		DifficultyLevel.Expert => 15000,
		_ => null
	};

	/// <summary>
	/// 最善手との評価値の差がこの値以内の手からランダムに選ぶ閾値を返す。
	/// Hard/Expert は常に最善手を指すため null。Python IPC の random_margin フィールドに対応する。
	/// </summary>
	public static int? GetRandomMargin(this DifficultyLevel difficulty) => difficulty switch
	{
		DifficultyLevel.Beginner or DifficultyLevel.Easy or DifficultyLevel.Medium => 10,
		_ => null
	};

	/// <summary>
	/// 難易度を日本語の表示文字列に変換する。
	/// </summary>
	/// <param name="difficulty">変換対象の難易度</param>
	/// <returns>"ビギナー" / "イージー" / "ノーマル" / "ハード" / "エキスパート" のいずれか</returns>
	public static string ToDisplayString(this DifficultyLevel difficulty) => difficulty switch
	{
		DifficultyLevel.Beginner => "ビギナー",
		DifficultyLevel.Easy => "イージー",
		DifficultyLevel.Medium => "ノーマル",
		DifficultyLevel.Hard => "ハード",
		DifficultyLevel.Expert => "エキスパート",
		_ => "不明"
	};
}
