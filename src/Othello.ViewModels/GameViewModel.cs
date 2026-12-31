using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using Technopro.Othello.Core.AI;
using Technopro.Othello.Core.Game;
using Technopro.Othello.Core.Kifu;
using Technopro.Othello.Core.Models;
using Technopro.Othello.Core.Rules;
using Technopro.Othello.Core.Settings;
using Technopro.Othello.Core.Stats;

namespace Technopro.Othello.ViewModels;

/// <summary>
/// オセロゲーム全体を制御する主要 ViewModel。
/// GameEngine（ゲームロジック）と PythonSubprocessAI（AI）を保持し、
/// UI へのデータバインディングを通じてゲームの状態を表示する。
/// WPF・WinUI3 両方から参照される共有 ViewModel。
/// </summary>
public partial class GameViewModel : ViewModelBase, IDisposable
{
	/// <summary>AI 着手前に挿入する演出用待機時間（ミリ秒）。</summary>
	private const int AiMoveDelayMs = 300;
	/// <summary>AI の連続手番（自分のパス後など）の前に挿入する演出用待機時間（ミリ秒）。</summary>
	private const int AiTurnDelayMs = 500;
	/// <summary>石の反転アニメーション全体の所要時間（ミリ秒）。IsBeingFlipped が True を維持する時間。</summary>
	private const int FlipAnimationDurationMs = 300;

	/// <summary>
	/// ヒント計算専用 AI のファクトリ。呼び出しごとに新しいインスタンスを生成する。
	/// AlphaBetaAI は内部に可変な置換表（Dictionary）を持つため、単一インスタンスを
	/// 複数の並行ヒント計算で共有すると破損しうる（Issue #117）。使い捨てにすることで
	/// 共有ミュータブル状態そのものを無くす。ZobristTable は static readonly のため
	/// 毎回生成しても初期化コストは無い。
	/// </summary>
	private readonly Func<DifficultyLevel, IAIStrategy> _hintAiFactory;

	/// <summary>
	/// ヒント計算の世代カウンタ。RefreshHintAsync 開始時にインクリメントし、
	/// 完了時に自分の世代が最新でなければ結果の反映をスキップする。
	/// AlphaBetaAI.GetBestMove は中断不能な同期メソッドのため、古い呼び出しが
	/// 新しい呼び出しより後に完了することがあり、その際に古い結果で新しい結果を
	/// 上書きしないようにするための仕組み（Issue #117）。
	/// </summary>
	private int _hintRequestVersion;

	private readonly GameEngine _engine = new();

	/// <summary>難易度から AI 実装を生成するファクトリ（テスト時はモックを注入できる）。</summary>
	private readonly Func<DifficultyLevel, IAIStrategy> _aiFactory;

	/// <summary>CPU vs CPU モード専用 AI ファクトリ（既定は AlphaBetaAI）。</summary>
	private readonly Func<DifficultyLevel, IAIStrategy> _cpuVsCpuAiFactory;

	/// <summary>現在のゲームで使用している AI（IDisposable なら破棄時に Dispose する）。</summary>
	private IAIStrategy? _ai;
	private CancellationTokenSource? _cts;

	// --- バッキングフィールド ---
	private int _blackScore;
	private int _whiteScore;
	private string _currentPlayerDisplay = "黒のターン";
	private string _statusMessage = "ゲーム開始";
	private DifficultyLevel _difficulty = DifficultyLevel.Medium;
	private bool _isGameInProgress;
	private bool _isAIThinking;
	private bool _isHintEnabled;
	private PlayerColor _humanColor = PlayerColor.Black;
	private GameMode _gameMode = GameMode.HumanVsCpu;
	private DifficultyLevel _blackDifficulty = DifficultyLevel.Medium;
	private DifficultyLevel _whiteDifficulty = DifficultyLevel.Medium;
	private bool _isPaused;
	private int _cpuVsCpuDelayIndex = 1; // 0=500ms, 1=1000ms, 2=2000ms, 3=3000ms
	private IAIStrategy? _blackCpuAi;
	private IAIStrategy? _whiteCpuAi;

	// Undo は RaiseCanExecuteChanged を呼べるよう RelayCommand 型で保持する
	private readonly RelayCommand _undoCommand;
	private readonly RelayCommand _pauseCommand;

	// --- 棋譜収集 ---
	private readonly List<KifuMove> _kifuMoves = new();
	// RecordMove() 呼び出しごとに _kifuMoves へ追加したエントリ数（1 or 2）。
	// _engine.Undo() 1 回につき末尾から 1 件 pop して同数だけ _kifuMoves を巻き戻す（OnUndo 参照）。
	private readonly List<int> _kifuMoveEntryCounts = new();
	private KifuRecord? _lastKifuRecord;
	// 直前の着手位置（マーカー表示用）。RecordMove() で更新し、Undo 時は _kifuMoves から再計算する。
	private Position? _lastMovePosition;

	// --- スコア推移 ---
	public ObservableCollection<ScorePoint> ScoreHistory { get; } = new();

	// --- 棋力統計 ---
	private readonly IStatsRepository _statsRepo;

	/// <summary>棋力評価・統計 ViewModel（右パネルにバインドする）。</summary>
	public StatsViewModel Stats { get; }

	// --- 制限時間 ---
	private bool _isTimeLimitEnabled;
	private int _timeLimitSeconds;
	private int _remainingSeconds;
	private readonly TurnTimerService _turnTimer = new();
	private readonly string? _settingsFilePath;

	/// <summary>直近のゲームの棋譜。ゲーム終了後に設定され、新規ゲーム開始時に null にリセットされる。</summary>
	public KifuRecord? LastKifuRecord
	{
		get => _lastKifuRecord;
		private set => SetProperty(ref _lastKifuRecord, value);
	}

	/// <summary>制限時間モードが有効かどうか。ゲーム開始前のみ変更可能。変更はタイマーへ即時反映する。</summary>
	public bool IsTimeLimitEnabled
	{
		get => _isTimeLimitEnabled;
		set
		{
			if (!SetProperty(ref _isTimeLimitEnabled, value)) return;
			RestartTurnTimer();
			SaveSettings();
		}
	}

	/// <summary>1 手あたりの制限時間（秒）。ゲーム開始前のみ変更可能。変更はタイマーへ即時反映する。</summary>
	public int TimeLimitSeconds
	{
		get => _timeLimitSeconds;
		set
		{
			value = Math.Clamp(value, OthelloSettings.MinTimeLimitSeconds, OthelloSettings.MaxTimeLimitSeconds);
			// 入力欄はフォーカスを失うたびに値を書き戻すため、変化がなければカウントダウンを維持する
			if (SetProperty(ref _timeLimitSeconds, value))
				RestartTurnTimer();
		}
	}

	/// <summary>
	/// 設定を設定ファイルに保存する。制限時間の秒数は UI 層から TextBox 確定時に呼ぶ。
	/// 保存に失敗しても例外は投げず、ログに残すのみとする（設定保存の失敗でゲームを止めないため）。
	/// </summary>
	public void SaveSettings()
	{
		// ファイル全体を置き換えるため、変えていない項目もすべて書き出す
		var settings = new OthelloSettings
		{
			IsTimeLimitEnabled = _isTimeLimitEnabled,
			TimeLimitSeconds = _timeLimitSeconds,
			DifficultyIndex = DifficultyIndex,
			HumanColorIndex = HumanColorIndex,
			IsHintEnabled = _isHintEnabled,
			GameModeIndex = GameModeIndex,
			BlackDifficultyIndex = BlackDifficultyIndex,
			WhiteDifficultyIndex = WhiteDifficultyIndex,
			CpuVsCpuDelayIndex = _cpuVsCpuDelayIndex,
		};
		if (!OthelloSettingsManager.Save(settings, _settingsFilePath))
			Debug.WriteLine("設定の保存に失敗しました。");
	}

	/// <summary>現在の手番の残り秒数。制限時間 OFF または AI ターン中は 0。</summary>
	public int RemainingSeconds
	{
		get => _remainingSeconds;
		private set => SetProperty(ref _remainingSeconds, value);
	}

	/// <summary>初手前またはゲーム終了後のみ制限時間設定を変更できる。</summary>
	public bool IsTimeLimitEditable => !IsGameInProgress || _engine.IsInitialState;

	/// <summary>タイマーが動いているかどうか（制限時間表示の可視性に使う）。</summary>
	public bool IsTimerRunning => RemainingSeconds > 0;

	/// <summary>残り時間が 10 秒以下かどうか（UI の色変化トリガー）。</summary>
	public bool IsTimerWarning => RemainingSeconds > 0 && RemainingSeconds <= 10;

	/// <summary>残り時間テキスト（WinUI3 など MultiBinding が使えない環境向け）。</summary>
	public string RemainingSecondsText => $"{RemainingSeconds}秒";

	/// <summary>テスト用: 現在の盤面を返す（ViewModel 外から操作できるよう公開）。</summary>
	internal Board EngineCurrentBoard => _engine.CurrentBoard;

	public ObservableCollection<BoardSquareViewModel> BoardSquares { get; } = new();

	private string _aiEngineLabel = "AI: ?";
	/// <summary>現在使用中の AI バックエンド名（メニューバーに表示）。</summary>
	public string AiEngineLabel
	{
		get => _aiEngineLabel;
		private set => SetProperty(ref _aiEngineLabel, value);
	}

	private string _openingName = "";
	/// <summary>CPU が直近に打った定石の名前。まだなければ空文字。</summary>
	public string OpeningName
	{
		get => _openingName;
		private set
		{
			if (SetProperty(ref _openingName, value)) OnPropertyChanged(nameof(OpeningDisplay));
		}
	}

	/// <summary>ステータスバーに表示する定石の文言。定石名がなければ空文字。</summary>
	public string OpeningDisplay => OpeningName.Length == 0 ? "" : $"定石: {OpeningName}";

	public int BlackScore { get => _blackScore; set => SetProperty(ref _blackScore, value); }
	public int WhiteScore { get => _whiteScore; set => SetProperty(ref _whiteScore, value); }
	public string CurrentPlayerDisplay { get => _currentPlayerDisplay; set => SetProperty(ref _currentPlayerDisplay, value); }
	public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }
	public DifficultyLevel Difficulty
	{
		get => _difficulty;
		// 初手前（設定変更可能な間）に難易度を変えたら、新しい難易度で AI を作り直すため再起動する
		set
		{
			if (!SetProperty(ref _difficulty, value)) return;
			SaveSettings();
			RestartIfConfiguringBeforeFirstMove();
		}
	}

	public bool IsGameInProgress
	{
		get => _isGameInProgress;
		set
		{
			if (SetProperty(ref _isGameInProgress, value))
			{
				OnPropertyChanged(nameof(IsSettingsEditable));
				OnPropertyChanged(nameof(IsTimeLimitEditable));
			}
		}
	}

	// 未着手（初期盤面）の間は設定変更を許可する
	public bool IsSettingsEditable => !IsGameInProgress || _engine.IsInitialState;

	public bool IsAIThinking { get => _isAIThinking; set => SetProperty(ref _isAIThinking, value); }

	/// <summary>
	/// ヒント（AI 推奨手）表示のオン/オフ。
	/// オンにすると人間ターン時に非同期でヒントを計算してボードに反映する。
	/// </summary>
	public bool IsHintEnabled
	{
		get => _isHintEnabled;
		set
		{
			if (!SetProperty(ref _isHintEnabled, value)) return;
			SaveSettings();
			if (!value)
			{
				ClearHint();
			}
			else if (IsGameInProgress && _engine.CurrentPlayer == HumanColor)
			{
				_ = RefreshHintAsync(_cts!.Token);
			}
		}
	}

	public PlayerColor HumanColor
	{
		get => _humanColor;
		// 初手前に色を変えたら、手番割り当てが整合するようゲームを再起動する
		// （再起動しないと CurrentPlayer と HumanColor が食い違いソフトロックする）
		set
		{
			if (!SetProperty(ref _humanColor, value)) return;
			SaveSettings();
			RestartIfConfiguringBeforeFirstMove();
		}
	}

	/// <summary>
	/// 進行中かつ初手前（IsInitialState）であれば、現在の設定でゲームを再起動する。
	/// 難易度・色の変更を即座に反映し、設定と実ゲーム状態の不整合を防ぐ。
	/// </summary>
	private void RestartIfConfiguringBeforeFirstMove()
	{
		if (IsGameInProgress && _engine.IsInitialState)
			_ = StartNewGameAsync();
	}

	/// <summary>
	/// 難易度 ComboBox とバインドする 0 始まりインデックス（Beginner=0, Easy=1, Normal=2, Hard=3, Expert=4）。
	/// <see cref="DifficultyLevel"/> の整数値と 1:1 対応。
	/// </summary>
	public int DifficultyIndex
	{
		get => (int)Difficulty;
		set => Difficulty = (DifficultyLevel)value;
	}

	/// <summary>
	/// 人間の色 ComboBox とバインドする 0 始まりインデックス（黒=0, 白=1）。
	/// </summary>
	public int HumanColorIndex
	{
		get => HumanColor == PlayerColor.Black ? 0 : 1;
		set => HumanColor = value == 0 ? PlayerColor.Black : PlayerColor.White;
	}

	private PlayerColor AiColor => HumanColor.Opponent();

	/// <summary>
	/// 現在の対戦モード。
	/// CpuVsCpu に切り替えると現在のゲームを中断して「新規ゲーム待ち」状態に移行する。
	/// HumanVsCpu に切り替えると即座に新規ゲームを開始する。
	/// </summary>
	public GameMode GameMode
	{
		get => _gameMode;
		set
		{
			if (!SetProperty(ref _gameMode, value)) return;
			SaveSettings();
			OnPropertyChanged(nameof(GameModeIndex));
			OnPropertyChanged(nameof(IsCpuVsCpu));
			OnPropertyChanged(nameof(IsHumanVsCpu));

			if (IsCpuVsCpu)
				StopCurrentGameForModeChange();
			else
				_ = StartNewGameAsync();
		}
	}

	/// <summary>対戦モード ComboBox とバインドする 0 始まりインデックス（HumanVsCpu=0, CpuVsCpu=1）。</summary>
	public int GameModeIndex
	{
		get => (int)_gameMode;
		set => GameMode = (GameMode)value;
	}

	/// <summary>
	/// CPU vs CPU 用 AI（_blackCpuAi / _whiteCpuAi）を Dispose してから null にする。
	/// PythonSubprocessAI のような IDisposable な AI がリークしないようにする共通ヘルパー（Issue #118）。
	/// </summary>
	private void DisposeCpuAis()
	{
		(_blackCpuAi as IDisposable)?.Dispose();
		(_whiteCpuAi as IDisposable)?.Dispose();
		_blackCpuAi = null;
		_whiteCpuAi = null;
	}

	/// <summary>
	/// 盤面・棋譜・ScoreHistory を初期状態に戻し、関連する通知・盤面再描画を行う共通処理。
	/// <see cref="StopCurrentGameForModeChange"/> / <see cref="ApplyNewGameState"/> 両方から
	/// 呼ばれる（Issue #126: 2箇所の逐語重複を解消）。
	/// </summary>
	private void ResetGameStateForNewGame()
	{
		_engine.Initialize();
		_kifuMoves.Clear();
		_kifuMoveEntryCounts.Clear();
		_lastMovePosition = null;
		OpeningName = "";
		LastKifuRecord = null;
		ScoreHistory.Clear();
		RecordCurrentScore();
		OnPropertyChanged(nameof(IsSettingsEditable));
		OnPropertyChanged(nameof(IsTimeLimitEditable));
		RefreshBoardDisplay();
	}

	/// <summary>
	/// CPU vs CPU モードへの切替時に現在のゲームを中断し「新規ゲーム待ち」状態に移行する。
	/// ゲーム進行中でも呼び出し可能。
	/// </summary>
	private void StopCurrentGameForModeChange()
	{
		_cts?.Cancel();
		_cts?.Dispose();
		_cts = new CancellationTokenSource();
		IsAIThinking = false;
		IsPaused = false;

		(_ai as IDisposable)?.Dispose();
		_ai = null;
		DisposeCpuAis();

		IsGameInProgress = false;
		ResetGameStateForNewGame();
		StatusMessage = "新規ゲームボタンで CPU vs CPU 対戦を開始してください";
		UpdateScoreBoardState();
	}

	/// <summary>現在 CPU vs CPU モードかどうか。</summary>
	public bool IsCpuVsCpu => _gameMode == GameMode.CpuVsCpu;

	/// <summary>現在 人間 vs CPU モードかどうか。</summary>
	public bool IsHumanVsCpu => _gameMode == GameMode.HumanVsCpu;

	/// <summary>CPU vs CPU 時の黒AI難易度。初手前であれば変更と同時にゲームを再起動する。</summary>
	public DifficultyLevel BlackDifficulty
	{
		get => _blackDifficulty;
		set
		{
			if (!SetProperty(ref _blackDifficulty, value)) return;
			SaveSettings();
			OnPropertyChanged(nameof(BlackDifficultyIndex));
			if (IsCpuVsCpu) RestartIfConfiguringBeforeFirstMove();
		}
	}

	/// <summary>黒の難易度 ComboBox とバインドする 0 始まりインデックス（Beginner=0, Easy=1, Normal=2, Hard=3, Expert=4）。</summary>
	public int BlackDifficultyIndex
	{
		get => (int)_blackDifficulty;
		set => BlackDifficulty = (DifficultyLevel)value;
	}

	/// <summary>CPU vs CPU 時の白AI難易度。初手前であれば変更と同時にゲームを再起動する。</summary>
	public DifficultyLevel WhiteDifficulty
	{
		get => _whiteDifficulty;
		set
		{
			if (!SetProperty(ref _whiteDifficulty, value)) return;
			SaveSettings();
			OnPropertyChanged(nameof(WhiteDifficultyIndex));
			if (IsCpuVsCpu) RestartIfConfiguringBeforeFirstMove();
		}
	}

	/// <summary>白の難易度 ComboBox とバインドする 0 始まりインデックス（Beginner=0, Easy=1, Normal=2, Hard=3, Expert=4）。</summary>
	public int WhiteDifficultyIndex
	{
		get => (int)_whiteDifficulty;
		set => WhiteDifficulty = (DifficultyLevel)value;
	}

	private static readonly int[] CpuVsCpuDelayOptions = { 500, 1000, 2000, 3000 };

	/// <summary>自動再生速度 ComboBox とバインドする 0 始まりインデックス（0=500ms, 1=1000ms, 2=2000ms, 3=3000ms）。</summary>
	public int CpuVsCpuDelayIndex
	{
		get => _cpuVsCpuDelayIndex;
		set
		{
			if (!SetProperty(ref _cpuVsCpuDelayIndex, Math.Clamp(value, 0, 3))) return;
			_cpuVsCpuDelayMs = CpuVsCpuDelayOptions[_cpuVsCpuDelayIndex];
			OnPropertyChanged(nameof(CpuVsCpuDelayMs));
			SaveSettings();
		}
	}

	/// <summary>
	/// 現在の自動再生待機時間（ms）。インデックスから計算する。
	/// internal set: テスト時に 0 を設定して遅延をスキップできる。
	/// </summary>
	public int CpuVsCpuDelayMs
	{
		get => _cpuVsCpuDelayMs;
		internal set => SetProperty(ref _cpuVsCpuDelayMs, value);
	}

	private int _cpuVsCpuDelayMs = 1000;

	/// <summary>CPU vs CPU が一時停止中かどうか。</summary>
	public bool IsPaused
	{
		get => _isPaused;
		private set
		{
			if (!SetProperty(ref _isPaused, value)) return;
			OnPropertyChanged(nameof(PauseButtonContent));
		}
	}

	/// <summary>
	/// 一時停止 / 再開ボタンのラベル。
	/// 初手前の一時停止状態（新規ゲーム直後）は「開始」、途中一時停止は「再開」と表示する。
	/// </summary>
	public string PauseButtonContent => _isPaused
		? (_engine.IsInitialState ? "開始" : "再開")
		: "一時停止";

	public ICommand NewGameCommand { get; }
	public ICommand SquareClickedCommand { get; }
	public ICommand UndoCommand => _undoCommand;

	/// <summary>CPU vs CPU モードの一時停止 / 再開コマンド。</summary>
	public ICommand PauseCommand => _pauseCommand;

	/// <summary>
	/// 既定のコンストラクタ。実際の Python AI を使用する。
	/// ゲーム開始は呼び出し元（WPF/WinUI3 の Loaded イベント）が StartNewGameAsync() で行う。
	/// </summary>
	public GameViewModel() : this(null, startDeferred: true) { }

	/// <summary>
	/// AI ファクトリを注入できるコンストラクタ（テスト用にモック AI を差し込める）。
	/// </summary>
	/// <param name="aiFactory">難易度から IAIStrategy を生成するファクトリ。null の場合は Python AI を使う。</param>
	/// <param name="startDeferred">true のとき StartNewGame() をコンストラクタから呼ばない（View 側の Loaded イベントで呼び出す）。</param>
	/// <param name="settings">設定ファイル（null の場合はファイルから読み込む）。</param>
	/// <param name="cpuVsCpuAiFactory">CPU vs CPU モード専用 AI ファクトリ。null の場合は AlphaBetaAI を使う。テストで FakeAI を差し込める。</param>
	/// <param name="statsRepository">棋力統計リポジトリ。null の場合はファイル永続化実装を使う。</param>
	/// <param name="settingsFilePath">設定ファイルの保存先パス。null の場合は既定パス（%LOCALAPPDATA%）を使う。テストで一時ファイルを差し込める。</param>
	/// <param name="hintAiFactory">
	/// ヒント計算専用 AI ファクトリ。null の場合は呼び出しごとに新しい AlphaBetaAI を生成する。
	/// 呼び出しごとに新規インスタンスを生成する設計自体がスレッド安全性を保証する要（Issue #117）のため、
	/// テストで差し込む場合もこの前提を崩さないこと。
	/// </param>
	public GameViewModel(Func<DifficultyLevel, IAIStrategy>? aiFactory, bool startDeferred = false, OthelloSettings? settings = null, Func<DifficultyLevel, IAIStrategy>? cpuVsCpuAiFactory = null, IStatsRepository? statsRepository = null, string? settingsFilePath = null, Func<DifficultyLevel, IAIStrategy>? hintAiFactory = null)
	{
		_aiFactory = aiFactory ?? CreateDefaultAI;
		_cpuVsCpuAiFactory = cpuVsCpuAiFactory ?? CreateDefaultAI;
		_hintAiFactory = hintAiFactory ?? (d => new AlphaBetaAI(d));
		_statsRepo = statsRepository ?? new StatsRepository();
		Stats = new StatsViewModel(_statsRepo);
		_settingsFilePath = settingsFilePath;

		_turnTimer.Tick += OnTurnTimerTick;
		_turnTimer.Expired += OnTurnTimerExpired;

		// 設定ファイルから前回の設定を読み込む（注入されなければファイル、なければ既定値）
		var loadedSettings = settings ?? OthelloSettingsManager.Load(_settingsFilePath);
		_timeLimitSeconds = loadedSettings.TimeLimitSeconds;
		// setter を通すと読み込んだだけで書き戻してしまうため、フィールドへ直接代入する
		_isTimeLimitEnabled = loadedSettings.IsTimeLimitEnabled;
		_difficulty = (DifficultyLevel)loadedSettings.DifficultyIndex;
		_humanColor = loadedSettings.HumanColorIndex == 0 ? PlayerColor.Black : PlayerColor.White;
		_isHintEnabled = loadedSettings.IsHintEnabled;
		_gameMode = (GameMode)loadedSettings.GameModeIndex;
		_blackDifficulty = (DifficultyLevel)loadedSettings.BlackDifficultyIndex;
		_whiteDifficulty = (DifficultyLevel)loadedSettings.WhiteDifficultyIndex;
		_cpuVsCpuDelayIndex = loadedSettings.CpuVsCpuDelayIndex;
		_cpuVsCpuDelayMs = CpuVsCpuDelayOptions[_cpuVsCpuDelayIndex];

		NewGameCommand = new RelayCommand(() => _ = StartNewGameAsync());
		SquareClickedCommand = new RelayCommand<Position>(SquareClicked);

		_undoCommand = new RelayCommand(OnUndo, () =>
			!IsCpuVsCpu && _engine.GameState.IsGameInProgress() && !IsAIThinking && HasHumanMove());
		_pauseCommand = new RelayCommand(() => IsPaused = !_isPaused);

		InitializeBoard();

		if (!startDeferred)
			StartNewGame();
	}

	/// <summary>
	/// 人間の着手（パスを除く）が 1 手以上あるか。無い間は「戻す」対象がない。
	/// 人間が白のときは AI の初手だけが履歴にあるため、GameEngine.IsInitialState では判定できない（Issue #264）。
	/// </summary>
	private bool HasHumanMove() => _kifuMoves.Any(m => !m.IsPass && m.Player == HumanColor);

	/// <summary>
	/// 既定の AI 実装を生成する。Python サブプロセスを優先し、起動に失敗した場合は C# AI にフォールバックする。
	/// Task.Run 内（バックグラウンドスレッド）から呼ばれる可能性があるため、
	/// UI バインド済みプロパティ（AiEngineLabel 等）を更新しない。
	/// ラベル更新は ApplyNewGameState() で UI スレッド側が行う。
	/// </summary>
	private IAIStrategy CreateDefaultAI(DifficultyLevel difficulty)
	{
		try
		{
			return new PythonSubprocessAI(difficulty, AiScriptPaths.AiScriptPath);
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Python AI 起動失敗（C# AI で代替）: {ex.Message}");
			return new AlphaBetaAI(difficulty, Random.Shared);
		}
	}

	/// <summary>
	/// IsAIThinking / IsGameInProgress 変更時、および着手・Undo・新規ゲーム（IsSettingsEditable の通知）の際に
	/// Undo の CanExecute を再評価する。
	/// <see cref="RelayCommand"/> は CommandManager.RequerySuggested を購読しないため、
	/// WPF/WinUI3 いずれでも呼び出し元（本メソッド）からの明示的な通知が必須。
	/// </summary>
	protected override void OnPropertyChanged(string? propertyName = null)
	{
		base.OnPropertyChanged(propertyName);
		if (propertyName is nameof(IsAIThinking) or nameof(IsGameInProgress) or nameof(IsCpuVsCpu) or nameof(IsSettingsEditable))
			_undoCommand?.RaiseCanExecuteChanged();
	}

	private void InitializeBoard()
	{
		BoardSquares.Clear();
		for (int row = 0; row < 8; row++)
			for (int col = 0; col < 8; col++)
				BoardSquares.Add(new BoardSquareViewModel(new Position(row, col)));
	}

	/// <summary>
	/// ゲームを同期的に開始する（テスト・Console 用）。
	/// UI スレッドから呼ぶと FindPythonExecutable() でブロックする可能性がある。
	/// GUI アプリでは StartNewGameAsync() を使うこと。
	/// </summary>
	public void StartNewGame()
	{
		_cts?.Cancel();
		_cts?.Dispose();
		_cts = new CancellationTokenSource();
		// StartNewGameAsync と同様に、AI 生成中は前のゲームのタイマーを止める
		StopTurnTimer();
		IsAIThinking = false;
		LastKifuRecord = null;

		(_ai as IDisposable)?.Dispose();
		_ai = null;
		DisposeCpuAis();

		try
		{
			// 復元した対戦モードが CPU vs CPU の場合は、同期開始でも両方の AI が要る
			if (IsCpuVsCpu)
				(_blackCpuAi, _whiteCpuAi) = CreateCpuAis();
			else
				_ai = _aiFactory(Difficulty);
		}
		catch (Exception ex)
		{
			StatusMessage = $"AI の起動に失敗しました: {ex.Message}";
			IsGameInProgress = false;
			return;
		}

		ApplyNewGameState();
	}

	/// <summary>CPU vs CPU 用の黒と白の AI を生成する。</summary>
	private (IAIStrategy Black, IAIStrategy White) CreateCpuAis()
	{
		// 黒→白の順で生成する。白の生成が失敗した場合、既に生成済みの黒を
		// Dispose してから例外を再送出する（Issue #191: タプル式の同時評価では
		// 黒の生成成功後に白が失敗すると黒への参照が失われリークしていた）。
		var black = _cpuVsCpuAiFactory(BlackDifficulty);
		try
		{
			return (black, _cpuVsCpuAiFactory(WhiteDifficulty));
		}
		catch
		{
			(black as IDisposable)?.Dispose();
			throw;
		}
	}

	/// <summary>
	/// ゲームを非同期で開始する。AI ファクトリ呼び出しをバックグラウンドスレッドで実行し
	/// UI スレッドのブロックを防ぐ（WPF/WinUI3 の Loaded イベントから呼び出す）。
	/// </summary>
	public async Task StartNewGameAsync()
	{
		_cts?.Cancel();
		_cts?.Dispose();
		// ローカルに保持して「自分のCTS」として後で再入チェックに使う（F3）
		var cts = new CancellationTokenSource();
		_cts = cts;
		// AI 生成を待つ間に時間切れとなり、前の盤面へ自動着手されないようにする
		StopTurnTimer();
		IsAIThinking = false;
		IsPaused = false;
		LastKifuRecord = null;

		(_ai as IDisposable)?.Dispose();
		_ai = null;
		DisposeCpuAis();

		// CPU vs CPU モード: 既定では Human vs CPU と同じ CreateDefaultAI（Python サブプロセス起動を
		// 伴う I/O）が使われるため、Human vs CPU と同様にバックグラウンドスレッドで生成する（Issue #160）。
		if (IsCpuVsCpu)
		{
			(IAIStrategy Black, IAIStrategy White)? newCpuAis = null;
			try
			{
				newCpuAis = await Task.Run(CreateCpuAis);
			}
			catch (Exception ex)
			{
				StatusMessage = $"AI の起動に失敗しました: {ex.Message}";
				IsGameInProgress = false;
				return;
			}

			// await 完了後に別の StartNewGameAsync が既に始動していたら、
			// 新しく作った AI を破棄して早期 return する（二重初期化・プロセスリーク防止）（F3）
			if (cts.IsCancellationRequested)
			{
				(newCpuAis.Value.Black as IDisposable)?.Dispose();
				(newCpuAis.Value.White as IDisposable)?.Dispose();
				return;
			}

			_blackCpuAi = newCpuAis.Value.Black;
			_whiteCpuAi = newCpuAis.Value.White;
			ApplyNewGameState();
			return;
		}

		IAIStrategy? newAi = null;
		try
		{
			newAi = await Task.Run(() => _aiFactory(Difficulty));
		}
		catch (Exception ex)
		{
			StatusMessage = $"AI の起動に失敗しました: {ex.Message}";
			IsGameInProgress = false;
			return;
		}

		// await 完了後に別の StartNewGameAsync が既に始動していたら、
		// 新しく作った AI を破棄して早期 return する（二重初期化・プロセスリーク防止）（F3）
		if (cts.IsCancellationRequested)
		{
			(newAi as IDisposable)?.Dispose();
			return;
		}

		_ai = newAi;
		ApplyNewGameState();
	}

	/// <summary>
	/// AI 生成後の共通初期化処理（StartNewGame / StartNewGameAsync 両方から呼ばれる）。
	/// 常に UI スレッドから呼ばれる前提。AiEngineLabel の更新もここで行う。
	/// </summary>
	private void ApplyNewGameState()
	{
		AiEngineLabel = IsCpuVsCpu
			? $"黒: {_blackCpuAi!.EngineName} / 白: {_whiteCpuAi!.EngineName}"
			: _ai!.EngineName;

		// RestartTurnTimer()（RefreshBoardDisplay() 内で呼ばれる）が IsGameInProgress を見て
		// 起動判定するため、ResetGameStateForNewGame() より前に true にしておく必要がある（Issue #152）
		IsGameInProgress = true;
		ResetGameStateForNewGame();

		if (IsCpuVsCpu)
		{
			// 新規ゲーム直後は「開始」ボタン待ちの一時停止状態にする。
			// これにより初手が打たれる前に対戦モードを変更できる余地を確保する。
			IsPaused = true;
			StatusMessage = $"黒: {BlackDifficulty.ToDisplayString()}, 白: {WhiteDifficulty.ToDisplayString()} — 開始ボタンで対戦を始めてください";
			UpdateScoreBoardState();
			_ = ProcessCpuVsCpuTurnAsync(_cts!.Token);
		}
		else
		{
			string humanStr = HumanColor.ToDisplayString();
			string aiStr = AiColor.ToDisplayString();
			StatusMessage = $"ゲーム開始 - あなた: {humanStr}, AI: {aiStr}";
			UpdateScoreBoardState();

			if (AiColor == PlayerColor.Black)
				_ = ProcessAIMoveAsync(_cts!.Token);
		}
	}

	private void SquareClicked(Position pos)
	{
		if (IsCpuVsCpu) return;
		if (!IsGameInProgress || IsAIThinking)
			return;

		if (_engine.CurrentPlayer != HumanColor)
			return;

		HandlePlayerMove(pos);
	}

	private void HandlePlayerMove(Position position)
	{
		var result = _engine.MakeMove(position);
		if (!result.IsSuccess)
		{
			StatusMessage = result.Message;
			return;
		}

		RecordMove(HumanColor, position);
		RecordCurrentScore();

		AfterMoveApplied(result, _cts!.Token);
		_ = CheckAndProcessNextTurnAsync(_cts!.Token);
	}

	private async Task CheckAndProcessNextTurnAsync(CancellationToken ct)
	{
		try
		{
			UpdateScoreBoardState();

			if (!_engine.GameState.IsGameInProgress())
			{
				EndGame();
				return;
			}

			if (_engine.CurrentPlayer == AiColor)
			{
				// 待機中の Undo → 再着手で AI 処理が二重起動しないよう、待機前に思考中とする（Issue #261）
				IsAIThinking = true;
				try
				{
					await Task.Delay(AiTurnDelayMs, ct);
					// 遅延中に Undo 等で手番が変わっていた場合は AI 処理をスキップする
					if (_engine.CurrentPlayer != AiColor) return;
					await ProcessAIMoveAsync(ct);
				}
				finally
				{
					// AI を動かさずに抜ける経路（手番の変化、AI 未生成）でも解除する。
					// キャンセル時は新しいゲーム側が状態を持つため触らない
					if (!ct.IsCancellationRequested)
						IsAIThinking = false;
				}
			}
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			// 新規ゲーム等でキャンセルされた後の例外は無視する（古いタスクが新ゲームを壊さないため）
			if (ct.IsCancellationRequested) return;
			StatusMessage = $"ターン処理エラー: {ex.Message}";
		}
	}

	private async Task ProcessAIMoveAsync(CancellationToken ct)
	{
		// スレッド安全性の前提: このメソッドの await 後は UI の SynchronizationContext に
		// 戻るため、_engine へのアクセスは実質 UI スレッドからのみとなる。
		// SynchronizationContext のないテスト環境や非 UI 利用では別途直列化が必要。
		//
		// エンジンが手番のないプレイヤーを CurrentPlayer に残さない（AdvanceTurn が自動スキップ）ため、
		// ここに来た時点で AI には必ず有効手がある。明示的なパス処理は不要。
		// 待機完了後、継続が実行される前にキャンセルされた呼び出し元からも来るため、
		// 新しいゲームの状態に触れる前に確認する
		if (ct.IsCancellationRequested || !_engine.GameState.IsGameInProgress())
			return;

		if (_ai == null)
		{
			StatusMessage = "AI が初期化されていません。新規ゲームを開始してください。";
			IsGameInProgress = false;
			return;
		}

		IsAIThinking = true;
		StatusMessage = $"AI（{AiColor.ToDisplayString()}）が考え中...";

		try
		{
			await Task.Delay(AiMoveDelayMs, ct);

			var aiColor = AiColor;
			var ai = _ai;
			// _engine.CurrentBoard は可変な参照をそのまま返すため、RefreshHintAsync（Issue #117）と
			// 同様に呼び出し前に Clone してからバックグラウンドスレッドへ渡す（Issue #166）。
			var board = _engine.CurrentBoard.Clone();
			var bestMove = await Task.Run(() => ai.GetBestMove(board, aiColor), ct);

			ct.ThrowIfCancellationRequested();

			// Undo が遅延中に実行され手番が人間に戻っている場合は着手しない
			if (_engine.CurrentPlayer != AiColor) return;

			var moveResult = _engine.MakeMove(bestMove);
			if (!moveResult.IsSuccess)
			{
				StatusMessage = $"AI の手が無効でした: {moveResult.Message}";
				IsGameInProgress = false;
				(_ai as IDisposable)?.Dispose();
				_ai = null;
				return;
			}

			RecordMove(aiColor, bestMove);
			ShowOpeningName(ai);
			RecordCurrentScore();
			AfterMoveApplied(moveResult, ct);
			UpdateScoreBoardState();

			if (_engine.GameState.IsGameInProgress())
			{
				if (_engine.CurrentPlayer == AiColor)
				{
					await Task.Delay(AiTurnDelayMs, ct);
					await ProcessAIMoveAsync(ct);
				}
				else if (_engine.LastPassedPlayer != HumanColor)
				{
					// 人間がパスで飛ばされていない通常時のみ手番案内で上書きする
					StatusMessage = $"あなたの番です（{HumanColor.ToDisplayString()}）";
				}
			}
			else
			{
				EndGame();
			}
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			// 新規ゲーム等でキャンセルされた後の例外は無視する（古いタスクが新ゲームを壊さないため）
			if (ct.IsCancellationRequested) return;
			StatusMessage = $"AI エラー: {ex.Message}";
			IsGameInProgress = false;
			(_ai as IDisposable)?.Dispose();
			_ai = null;
		}
		finally
		{
			if (!ct.IsCancellationRequested)
				IsAIThinking = false;
		}
	}

	/// <summary>
	/// CPU vs CPU モードの自動対戦ループ。ゲーム終了まで黒・白交互に AI 着手を繰り返す。
	/// <see cref="IsPaused"/> が true の間は 100ms ごとにポーリングして待機する。
	/// </summary>
	private async Task ProcessCpuVsCpuTurnAsync(CancellationToken ct)
	{
		try
		{
			while (_engine.GameState.IsGameInProgress())
			{
				while (_isPaused)
					await Task.Delay(100, ct);

				ct.ThrowIfCancellationRequested();
				if (!_engine.GameState.IsGameInProgress()) break;

				var currentColor = _engine.CurrentPlayer;
				var ai = currentColor == PlayerColor.Black ? _blackCpuAi : _whiteCpuAi;
				if (ai == null) break;

				IsAIThinking = true;
				StatusMessage = $"AI（{currentColor.ToDisplayString()}）が考え中...";

				await Task.Delay(CpuVsCpuDelayMs, ct);

				var aiColor = currentColor;
				var aiRef = ai;
				// _engine.CurrentBoard は可変な参照をそのまま返すため、RefreshHintAsync（Issue #117）と
				// 同様に呼び出し前に Clone してからバックグラウンドスレッドへ渡す（Issue #166）。
				var board = _engine.CurrentBoard.Clone();
				var bestMove = await Task.Run(() => aiRef.GetBestMove(board, aiColor), ct);

				ct.ThrowIfCancellationRequested();
				if (_engine.CurrentPlayer != currentColor) break;

				var moveResult = _engine.MakeMove(bestMove);
				if (!moveResult.IsSuccess)
				{
					StatusMessage = $"AI の手が無効でした: {moveResult.Message}";
					IsGameInProgress = false;
					return;
				}

				RecordMove(currentColor, bestMove);
				ShowOpeningName(aiRef);
				RecordCurrentScore();
				AfterMoveApplied(moveResult, ct);
				UpdateScoreBoardState();

				IsAIThinking = false;
			}

			if (!ct.IsCancellationRequested)
				EndGame();
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			if (ct.IsCancellationRequested) return;
			StatusMessage = $"CPU vs CPU エラー: {ex.Message}";
			IsGameInProgress = false;
		}
		finally
		{
			if (!ct.IsCancellationRequested)
				IsAIThinking = false;
		}
	}

	/// <summary>
	/// 着手適用後の共通後処理（反転アニメーション起動・パス通知・編集可否通知・盤面再描画）。
	/// 人間・AI・CPU vs CPU いずれの着手経路からも呼ばれる（Issue #126: 3箇所の逐語重複を解消）。
	/// </summary>
	/// <param name="result">直前に適用した着手の結果（反転した石のリストを含む）</param>
	/// <param name="ct">反転アニメーションに渡すキャンセルトークン</param>
	private void AfterMoveApplied(MoveResult result, CancellationToken ct)
	{
		_ = AnimateFlipsAsync(result.FlippedPieces, ct);
		NotifyIfPassed();
		OnPropertyChanged(nameof(IsSettingsEditable));
		OnPropertyChanged(nameof(IsTimeLimitEditable));
		RefreshBoardDisplay();
	}

	/// <summary>
	/// <paramref name="ai"/> が直前に打った手に定石名があれば表示する。
	/// 定石を外れた後も、どの定石から進んだかが分かるように前の名前は残す。
	/// </summary>
	private void ShowOpeningName(IAIStrategy ai)
	{
		if (ai.LastOpeningName is { } name)
			OpeningName = name;
	}

	/// <summary>
	/// 直前のターン遷移で強制パスが発生していたら、その旨をステータスに表示する。
	/// </summary>
	private void NotifyIfPassed()
	{
		if (_engine.LastPassedPlayer is not { } passed)
			return;

		string who = !IsCpuVsCpu && passed == HumanColor
			? $"あなた（{passed.ToDisplayString()}）"
			: $"AI（{passed.ToDisplayString()}）";
		StatusMessage = $"{who} は打てる場所がないためパスしました";
	}

	private void OnUndo()
	{
		if (!_engine.Undo())
			return;

		// 巻き戻した盤面には当てはまらないため消す
		OpeningName = "";

		var undoCount = 1;
		if (_engine.GameState.IsGameInProgress() && _engine.CurrentPlayer == AiColor && _engine.Undo())
		{
			undoCount = 2;
		}

		// 初期エントリ (index 0) を残したまま末尾から削除する
		for (int i = 0; i < undoCount && ScoreHistory.Count > 1; i++)
			ScoreHistory.RemoveAt(ScoreHistory.Count - 1);

		// _engine.Undo() 1 回 = RecordMove() 1 回分なので、同じ回数だけ _kifuMoves も巻き戻す
		for (int i = 0; i < undoCount && _kifuMoveEntryCounts.Count > 0; i++)
		{
			int removeCount = _kifuMoveEntryCounts[^1];
			_kifuMoveEntryCounts.RemoveAt(_kifuMoveEntryCounts.Count - 1);
			_kifuMoves.RemoveRange(_kifuMoves.Count - removeCount, removeCount);
		}

		// 巻き戻し後に残っている最後の非パス手を「直前の着手」としてマーカーを復元する（なければ null）
		var lastRealMove = _kifuMoves.LastOrDefault(m => !m.IsPass);
		_lastMovePosition = lastRealMove != null
			? new Position(lastRealMove.Row!.Value, lastRealMove.Col!.Value)
			: null;

		OnPropertyChanged(nameof(IsSettingsEditable));
		OnPropertyChanged(nameof(IsTimeLimitEditable));
		RefreshBoardDisplay();
		UpdateScoreBoardState();

		// 2 回目の Undo が履歴不足で失敗し手番が AI のまま残った場合、AI の着手を再度トリガーする
		// （人間=白で AI の初手直後に Undo するとここに該当し、放置するとソフトロックする）
		if (_engine.GameState.IsGameInProgress() && _engine.CurrentPlayer == AiColor)
			_ = ProcessAIMoveAsync(_cts!.Token);
	}

	/// <summary>
	/// 反転する石の IsBeingFlipped を FlipAnimationDurationMs の間 true にして UI 層のアニメーションをトリガーする。
	/// fire-and-forget で呼び出す。
	/// </summary>
	private async Task AnimateFlipsAsync(IReadOnlyList<Position> flipped, CancellationToken ct = default)
	{
		if (flipped.Count == 0) return;

		var targets = BoardSquares
			.Where(sq => flipped.Contains(sq.Position))
			.ToList();

		try
		{
			foreach (var sq in targets)
				sq.IsBeingFlipped = true;

			// キャンセル時は OperationCanceledException が発生するが finally で IsBeingFlipped を戻す
			await Task.Delay(FlipAnimationDurationMs, ct);
		}
		catch (OperationCanceledException) { }
		finally
		{
			foreach (var sq in targets)
				sq.IsBeingFlipped = false;
		}
	}

	private void RefreshBoardDisplay()
	{
		int index = 0;
		for (int row = 0; row < 8; row++)
		{
			for (int col = 0; col < 8; col++)
			{
				BoardSquares[index].SetPiece(_engine.CurrentBoard.GetPiece(row, col));
				index++;
			}
		}

		var validSet = !IsCpuVsCpu && _engine.CurrentPlayer == HumanColor
			? new HashSet<Position>(_engine.GetValidMoves(HumanColor))
			: new HashSet<Position>();

		foreach (var square in BoardSquares)
			square.IsValidMove = validSet.Contains(square.Position);

		foreach (var square in BoardSquares)
			square.IsLastMove = square.Position == _lastMovePosition;

		ClearHint();
		if (IsHintEnabled && !IsCpuVsCpu && IsGameInProgress && _engine.CurrentPlayer == HumanColor)
			_ = RefreshHintAsync(_cts!.Token);

		UpdateCurrentPlayerDisplay();

		// 人間ターン開始時にタイマーを（再）起動する
		RestartTurnTimer();
	}

	// ===== 制限時間タイマー（カウントダウン本体は TurnTimerService に分離。Issue #127） =====

	/// <summary>
	/// 人間ターン開始時にカウントダウンタイマーを起動する。
	/// 制限時間 OFF、AI ターン、または新規ゲームの AI 準備中（_ai が未生成）の場合は起動しない。
	/// </summary>
	private void RestartTurnTimer()
	{
		_turnTimer.Stop();

		if (!IsTimeLimitEnabled || !IsGameInProgress || _engine.CurrentPlayer != HumanColor || IsCpuVsCpu || _ai == null)
			return;

		_turnTimer.Start(TimeLimitSeconds);
	}

	/// <summary>タイマーを停止して残り時間を 0 にリセットする。</summary>
	private void StopTurnTimer() => _turnTimer.Stop();

	/// <summary>
	/// TurnTimerService.Tick のハンドラ。UI スレッドの SynchronizationContext で再開するため
	/// Dispatcher.Invoke 不要。
	/// </summary>
	private void OnTurnTimerTick(int remaining)
	{
		RemainingSeconds = remaining;
		OnPropertyChanged(nameof(IsTimerRunning));
		OnPropertyChanged(nameof(IsTimerWarning));
		OnPropertyChanged(nameof(RemainingSecondsText));
	}

	/// <summary>
	/// TurnTimerService.Expired のハンドラ。時間切れ時に推奨手を強制着手する。
	/// </summary>
	private void OnTurnTimerExpired()
	{
		if (IsTimeLimitEnabled && IsGameInProgress && _engine.CurrentPlayer == HumanColor)
		{
			StatusMessage = "時間切れ！自動着手します";
			ForcePlayRecommendedMove();
		}
	}

	/// <summary>
	/// ヒントと同じ AI の推奨手を強制着手する。制限時間切れ時に呼ばれる。
	/// </summary>
	public void ForcePlayRecommendedMove()
	{
		var validMoves = OthelloRules.GetValidMoves(_engine.CurrentBoard, HumanColor);
		if (validMoves.Count == 0) return;
		// 深さ 2 の探索はすぐ終わるため同期で呼ぶ（非同期にすると計算中の Undo・新規ゲームと競合する）
		Position move;
		try
		{
			move = _hintAiFactory(DifficultyLevel.Easy).GetBestMove(_engine.CurrentBoard.Clone(), HumanColor);
		}
		catch
		{
			// 時間切れのまま手番が止まらないように、AI が失敗しても必ず打つ
			move = validMoves[0];
		}
		HandlePlayerMove(move);
	}

	/// <summary>
	/// C# AI（depth=2）で推奨手を非同期計算し、該当マスの IsHint を true にする。
	/// 人間ターン時のみ呼ばれ、IsHintEnabled が false になった時点でキャンセルされる。
	/// </summary>
	private async Task RefreshHintAsync(CancellationToken ct)
	{
		// 自分の世代番号を控える。AlphaBetaAI.GetBestMove は中断不能な同期メソッドのため、
		// 後から起動した呼び出しの方が先に完了することもある。完了時にこの番号が最新でなければ
		// 結果を破棄することで、古い局面のヒントが新しい局面の結果を上書きすることを防ぐ。
		var version = Interlocked.Increment(ref _hintRequestVersion);
		var board = _engine.CurrentBoard.Clone();
		var player = HumanColor;
		// 呼び出しごとに新規インスタンスを生成する（置換表の共有を避ける。Issue #117）。
		var ai = _hintAiFactory(DifficultyLevel.Easy);
		Position hint;
		try
		{
			hint = await Task.Run(() => ai.GetBestMove(board, player), ct);
		}
		catch (OperationCanceledException) { return; }
		catch { return; }

		if (version != _hintRequestVersion) return; // より新しい要求が既に発行されている → 破棄
		if (ct.IsCancellationRequested || !IsHintEnabled) return;

		foreach (var sq in BoardSquares)
			sq.IsHint = sq.Position == hint;
	}

	private void ClearHint()
	{
		foreach (var sq in BoardSquares)
			sq.IsHint = false;
	}

	private void UpdateScoreBoardState()
	{
		BlackScore = _engine.BlackScore;
		WhiteScore = _engine.WhiteScore;
		UpdateCurrentPlayerDisplay();
	}

	private void UpdateCurrentPlayerDisplay()
	{
		if (_engine.GameState.IsGameInProgress())
		{
			if (IsCpuVsCpu)
			{
				CurrentPlayerDisplay = $"AI（{_engine.CurrentPlayer.ToDisplayString()}）のターン";
			}
			else
			{
				bool isHumanTurn = _engine.CurrentPlayer == HumanColor;
				string name = isHumanTurn
					? $"あなた（{HumanColor.ToDisplayString()}）"
					: $"AI（{AiColor.ToDisplayString()}）";
				CurrentPlayerDisplay = $"{name} のターン";
			}
		}
		else
		{
			var (winner, _, _) = _engine.GetResult();
			if (IsCpuVsCpu)
			{
				CurrentPlayerDisplay = winner == null
					? "引き分け"
					: $"AI（{winner.Value.ToDisplayString()}）の勝利!";
			}
			else
			{
				CurrentPlayerDisplay = winner == null
					? "引き分け"
					: (winner == HumanColor ? "あなたの勝利!" : "AI の勝利!");
			}
		}
	}

	private void EndGame()
	{
		StopTurnTimer();
		IsGameInProgress = false;

		(_ai as IDisposable)?.Dispose();
		_ai = null;
		DisposeCpuAis();

		var (winner, blackCount, whiteCount) = _engine.GetResult();
		if (IsCpuVsCpu)
		{
			StatusMessage = winner == null
				? $"引き分け (黒: {blackCount}, 白: {whiteCount})"
				: $"AI（{winner.Value.ToDisplayString()}）の勝利 (黒: {blackCount}, 白: {whiteCount})";
		}
		else
		{
			StatusMessage = winner == null
				? $"引き分け (黒: {blackCount}, 白: {whiteCount})"
				: $"{(winner == HumanColor ? "あなた" : "AI")} の勝利 (黒: {blackCount}, 白: {whiteCount})";
		}

		LastKifuRecord = new KifuRecord(
			Version: 1,
			PlayedAt: DateTimeOffset.Now,
			HumanColor: IsCpuVsCpu ? PlayerColor.Black : HumanColor,
			Difficulty: IsCpuVsCpu ? BlackDifficulty : Difficulty,
			Result: winner,
			Moves: _kifuMoves.ToArray(),
			FinalScore: new KifuFinalScore(blackCount, whiteCount),
			Mode: GameMode);

		RecordStatsIfHumanGame(winner, blackCount, whiteCount);
	}

	private void RecordStatsIfHumanGame(PlayerColor? winner, int blackCount, int whiteCount)
	{
		if (IsCpuVsCpu) return;

		var moveCount = _kifuMoves.Count(m => !m.IsPass);
		var winMargin = winner == HumanColor
			? Math.Abs(blackCount - whiteCount)
			: 0;

		var stats = _statsRepo.Load();
		stats.RecordResult(winner, HumanColor, Difficulty, moveCount, winMargin);
		_statsRepo.Save(stats);
		Stats.Refresh();
	}

	/// <summary>
	/// 着手を棋譜に追加する。MakeMove 後に呼ぶことで LastPassedPlayer のパス情報も記録する。
	/// </summary>
	private void RecordMove(PlayerColor player, Position position)
	{
		int before = _kifuMoves.Count;
		_kifuMoves.Add(new KifuMove(player, position.Row, position.Column));
		if (_engine.LastPassedPlayer is { } passed)
			_kifuMoves.Add(new KifuMove(passed, IsPass: true));
		_kifuMoveEntryCounts.Add(_kifuMoves.Count - before);
		_lastMovePosition = position;
	}

	private void RecordCurrentScore()
	{
		ScoreHistory.Add(new ScorePoint(ScoreHistory.Count, _engine.BlackScore, _engine.WhiteScore));
	}

	public void Dispose()
	{
		_cts?.Cancel();
		_cts?.Dispose();
		_cts = null;

		_turnTimer.Tick -= OnTurnTimerTick;
		_turnTimer.Expired -= OnTurnTimerExpired;
		_turnTimer.Dispose();

		(_ai as IDisposable)?.Dispose();
		_ai = null;
		DisposeCpuAis();
	}
}
