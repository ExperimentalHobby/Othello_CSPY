namespace Technopro.Othello.Core.AI;

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Technopro.Othello.Core.Models;

/// <summary>
/// Python サブプロセスと JSON / stdin-stdout で通信する AI 実装。
/// IAIStrategy を実装し、GetBestMove が呼ばれるたびに盤面情報を JSON で送信し、
/// Python 側のアルファベータ探索結果（着手座標）を受信して返す。
///
/// IPC プロトコル:
///   C# → Python (stdin): {"board": [[int,...]], "player": int, "depth": int}
///   Python → C# (stdout): {"row": int, "col": int}  or  {"error": string}
///
/// プロセスのライフサイクル:
///   コンストラクタで Python プロセスを起動し、Dispose で終了させる。
///   1 ゲームにつき 1 プロセスを維持することで Python 起動コストを分散する。
/// </summary>
public sealed class PythonSubprocessAI : IAIStrategy, IDisposable
{
	/// <summary>Python AI からの応答を待つ最大時間（ミリ秒）。Hard 難易度は時間がかかるため十分な余裕を持つ。</summary>
	private const int AiResponseTimeoutMs = 60_000;
	/// <summary>Python 実行可能ファイルの候補を検出する際のプロセス起動タイムアウト（ミリ秒）。</summary>
	private const int PythonProbeTimeoutMs = 3_000;

	/// <summary>
	/// テスト専用: GetBestMove の応答待ちタイムアウトを上書きする。null なら既定の
	/// AiResponseTimeoutMs（60秒）を使う。タイムアウト系の異常系テストで実際に60秒待たずに
	/// 検証するために使用する（Issue #159）。
	/// </summary>
	private readonly int? _responseTimeoutMsOverride;

	/// <summary>異常終了後に stderr の読み取り完了を待つ上限（ミリ秒）。</summary>
	private const int StderrDrainTimeoutMs = 3000;

	/// <summary>起動した Python プロセスの参照</summary>
	private readonly Process _process;

	/// <summary>
	/// Python プロセスの標準エラー出力を非同期で蓄積するバッファ。
	/// 稼働中に stderr をドレインし続けることでパイプ詰まりによるデッドロックを防ぐ。
	/// </summary>
	private readonly StringBuilder _stderrBuffer = new();

	/// <summary>Dispose 後の多重呼び出しを防ぐフラグ</summary>
	private bool _disposed;

	/// <summary>
	/// 要求の送信と応答の受信を 1 組ずつ直列化する（Issue #261）。
	/// <see cref="Dispose"/> は応答待ちのプロセスを終了できるよう、このロックを取らない。
	/// </summary>
	private readonly Lock _requestGate = new();

	/// <summary>この AI インスタンスの難易度（探索深さの決定に使用）</summary>
	public DifficultyLevel Difficulty { get; }

	/// <summary>
	/// UI 表示用バックエンド名。プロセス起動後のハンドシェイク（ai.py が出力する {"backend": ...}）
	/// を読んで確定させる。ファイル存在チェックではなく実際の import 結果を反映する。
	/// </summary>
	public string EngineName { get; private set; }

	/// <inheritdoc/>
	public string? LastOpeningName { get; private set; }

	/// <summary>
	/// 指定した難易度とスクリプトパスで Python AI プロセスを起動する。
	/// </summary>
	/// <param name="difficulty">AI の難易度（探索深さに影響）</param>
	/// <param name="pythonScriptPath">ai.py の絶対パス</param>
	/// <exception cref="FileNotFoundException">ai.py が指定パスに存在しない場合</exception>
	/// <exception cref="InvalidOperationException">Python が見つからない場合</exception>
	public PythonSubprocessAI(DifficultyLevel difficulty, string pythonScriptPath)
		: this(difficulty, pythonScriptPath, responseTimeoutMsOverride: null)
	{
	}

	/// <summary>テスト専用: 応答待ちタイムアウトを指定できるコンストラクタ（Issue #159）。</summary>
	internal PythonSubprocessAI(DifficultyLevel difficulty, string pythonScriptPath, int? responseTimeoutMsOverride)
	{
		_responseTimeoutMsOverride = responseTimeoutMsOverride;
		Difficulty = difficulty;
		// ハンドシェイクを読む前のデフォルト（ファイル存在ベース）。
		// プロセス起動後に上書きされる。
		EngineName = AiScriptPaths.IsRustAvailable ? "AI: Rust" : "AI: Python";

		// スクリプトの存在を事前確認し、見つからない場合は明確なエラーを出す
		if (!File.Exists(pythonScriptPath))
			throw new FileNotFoundException(
				$"Python スクリプトが見つかりません: {pythonScriptPath}\n" +
				"dotnet build を実行してファイルが出力ディレクトリにコピーされているか確認してください。");

		// OS に合わせた Python 実行ファイルを自動検出する（Lazy キャッシュで2回目以降は即時）
		string pythonExe = _pythonExeCache.Value;

		// スクリプトと同じディレクトリを作業ディレクトリにすることで
		// ai.py が board.py / evaluator.py / alpha_beta.py を import できるようにする
		string scriptDir = Path.GetDirectoryName(pythonScriptPath)!;

		// BOM なし UTF-8 エンコーディング。
		// Encoding.UTF8 は BOM 付きのため、Python 側で json.loads が
		// "Expecting value: line 1 column 1 (char 0)" で失敗する原因となる。
		var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

		var startInfo = new ProcessStartInfo
		{
			FileName = pythonExe,
			WorkingDirectory = scriptDir,          // import 解決に必要
			UseShellExecute = false,
			RedirectStandardInput = true,         // C# から Python へ JSON を送る
			RedirectStandardOutput = true,         // Python から C# へ結果を受け取る
			RedirectStandardError = true,         // Python の例外スタックをキャプチャする
			CreateNoWindow = true,
			StandardInputEncoding = utf8NoBom,   // BOM なし: Python の json.loads を正常動作させる
			StandardOutputEncoding = utf8NoBom,
			StandardErrorEncoding = utf8NoBom,
		};
		// -u: stdout/stdin をアンバッファードにして応答遅延を防ぐ。
		// ArgumentList を使うことでスクリプトパスのクォート・エスケープを .NET に任せる
		startInfo.ArgumentList.Add("-u");
		startInfo.ArgumentList.Add(pythonScriptPath);
		// Python の I/O エンコーディングを明示的に UTF-8 に設定する
		startInfo.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

		_process = new Process { StartInfo = startInfo };

		// stderr を非同期で読み続けてバッファに蓄積する。
		// 同期 ReadToEnd と異なり、稼働中でもパイプを詰まらせずにエラー出力を回収できる。
		_process.ErrorDataReceived += (_, e) =>
		{
			if (e.Data == null) return;
			lock (_stderrBuffer)
				_stderrBuffer.AppendLine(e.Data);
		};

		_process.Start();
		try
		{
			_process.BeginErrorReadLine();

			// ai.py は起動直後に {"backend": "rust"|"python"} を 1 行出力する。
			// これを読んで EngineName を確定させる（ファイル存在チェックより信頼性が高い）。
			var handshake = ReadLineWithTimeout(timeoutMs: 5_000);
			if (handshake != null)
			{
				using var doc = JsonDocument.Parse(handshake);
				if (doc.RootElement.TryGetProperty("backend", out var backend))
					EngineName = backend.GetString() == "rust" ? "AI: Rust" : "AI: Python";
			}
		}
		catch
		{
			try { _process.Kill(entireProcessTree: true); } catch { /* Kill 失敗は無視 */ }
			_process.Dispose();
			_process = null!;
			throw;
		}
	}

	/// <summary>
	/// 盤面と手番を Python AI に送信し、最善手の座標を返す。
	/// Python プロセスが応答しない場合は stderr の内容を含む例外を投げる。
	/// 複数スレッドから呼ばれた場合は 1 件ずつ処理する。
	/// </summary>
	/// <param name="board">現在の盤面（変更しない）</param>
	/// <param name="playerColor">AI が担当するプレイヤーの色</param>
	/// <returns>AI が選択した着手先の Position</returns>
	/// <exception cref="ObjectDisposedException">Dispose 済みのインスタンスを呼び出した場合</exception>
	/// <exception cref="InvalidOperationException">Python プロセスが応答しない、またはエラーを返した場合</exception>
	public Position GetBestMove(Board board, PlayerColor playerColor)
	{
		lock (_requestGate)
			return RequestBestMove(board, playerColor);
	}

	/// <summary>
	/// 盤面・手番と、難易度から決まる探索条件を要求 JSON にシリアライズする。
	/// </summary>
	internal static string BuildRequestJson(DifficultyLevel difficulty, Board board, PlayerColor playerColor)
	{
		var request = new
		{
			board = SerializeBoard(board),
			player = (int)playerColor,                    // 1=黒, 2=白
			depth = difficulty.GetSearchDepth(),          // 難易度に応じた探索深さ
			time_ms = difficulty.GetTimeLimitMs(),        // Hard/Expert のみ反復深化の時間制限
			random_margin = difficulty.GetRandomMargin()  // 低〜中難易度のみ近い手からランダムに選ぶ
		};
		return JsonSerializer.Serialize(request);
	}

	/// <summary>1 件分の要求を送信し、応答を受け取る。<see cref="_requestGate"/> を保持して呼ぶ。</summary>
	private Position RequestBestMove(Board board, PlayerColor playerColor)
	{
		// Dispose 後の呼び出しを早期に弾く
		ObjectDisposedException.ThrowIf(_disposed, this);

		// プロセスが既に終了していれば通信不可
		if (_process.HasExited)
		{
			DrainStderrIfExited();
			throw new InvalidOperationException(ReadProcessError("Python プロセスが予期せず終了しました"));
		}

		string json = BuildRequestJson(Difficulty, board, playerColor);
		try
		{
			_process.StandardInput.WriteLine(json);   // 改行を区切り記号として使用
			_process.StandardInput.Flush();            // バッファをフラッシュして即座に Python 側へ届ける
		}
		catch (IOException)
		{
			// 直前の HasExited チェック後、書き込み前にプロセスが終了した場合（TOCTOU）。
			// 閉じたパイプへの書き込みは IOException になるため、他の「プロセス終了」検知と
			// 同じエラーメッセージ経路に統一する（Issue #188）。
			DrainStderrIfExited();
			throw new InvalidOperationException(ReadProcessError("Python プロセスが予期せず終了しました"));
		}

		// Python 側から 1 行（JSON）を読む（タイムアウト付き）
		// ReadLine() はプロセスが応答しない場合に無限ブロックするため、スレッドで制限する
		string? response = ReadLineWithTimeout(timeoutMs: _responseTimeoutMsOverride ?? AiResponseTimeoutMs);
		if (response == null)
		{
			DrainStderrIfExited();
			throw new InvalidOperationException(ReadProcessError("Python AI プロセスが応答しませんでした"));
		}

		// JSON を解析して着手座標を取り出す
		using var doc = JsonDocument.Parse(response);

		// Python 側でエラーが発生した場合はその内容を例外として投げる
		if (doc.RootElement.TryGetProperty("error", out var errorProp))
			throw new InvalidOperationException($"Python AI エラー: {errorProp.GetString()}");

		int row = doc.RootElement.GetProperty("row").GetInt32();
		int col = doc.RootElement.GetProperty("col").GetInt32();
		LastOpeningName = doc.RootElement.TryGetProperty("opening", out var openingProp)
			? openingProp.GetString()
			: null;
		return new Position(row, col);
	}

	/// <summary>
	/// 指定したタイムアウト時間内に StandardOutput から 1 行読み取る。
	/// タイムアウトした場合は Python プロセスを強制終了して TimeoutException を投げる。
	/// </summary>
	/// <param name="timeoutMs">タイムアウトのミリ秒数</param>
	/// <returns>読み取った行（プロセス終了でストリームが閉じた場合は null）</returns>
	/// <exception cref="TimeoutException">指定時間内に応答がなかった場合</exception>
	private string? ReadLineWithTimeout(int timeoutMs)
	{
		// ReadLineAsync を使い、専用スレッドを生成せずにタイムアウトを掛ける。
		// この呼び出し自体は Task.Run 上のスレッドプールスレッドで実行されるため、Wait によるブロックは許容する。
		var readTask = _process.StandardOutput.ReadLineAsync();

		bool completed;
		try
		{
			completed = readTask.Wait(timeoutMs);
		}
		catch (AggregateException ae)
		{
			// 読み取り中に発生した例外は元のスタックトレースを保持して再スローする
			System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ae.InnerException ?? ae).Throw();
			throw; // 到達しない（コンパイラの確定代入を満たすため）
		}

		if (!completed)
		{
			// タイムアウト: Python プロセスを強制終了する
			try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
			// Kill 後も readTask 自体は待機を続けており、いずれ完了/失敗するがここでは
			// 観測しない。放置すると失敗時に UnobservedTaskException となりうるため、
			// 結果を破棄する継続を付けて明示的に観測しておく。
			readTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
			throw new TimeoutException(
				$"Python AI が {timeoutMs / 1000} 秒以内に応答しませんでした。Hard 難易度では数秒かかる場合があります。");
		}

		return readTask.Result;
	}

	/// <summary>
	/// stderr の非同期読み取りが完了するまで、時間上限付きでプロセス終了を待つ。
	/// <see cref="Process.HasExited"/> が true であることはリダイレクトされたストリームの読み取り完了を
	/// 保証しない（.NET Process クラスの既知の注意点）うえ、パイプ切断（IOException・stdout の EOF）は
	/// HasExited が true になるより先に観測されうる。そのため HasExited を条件にせず必ず待機する
	/// （Issue #188 / #219）。<see cref="ReadProcessError"/> の呼び出し前に使う。
	/// </summary>
	private void DrainStderrIfExited()
	{
		// タイムアウト付きの WaitForExit は非同期出力の読み取り完了を保証しないため、
		// プロセス終了を確認できた場合に限り引数なし版で EOF まで待つ。
		// 終了しない場合（stdout だけ閉じて生存し続ける等）でも固まらないよう上限を設ける。
		if (_process.WaitForExit(StderrDrainTimeoutMs))
			_process.WaitForExit();
	}

	/// <summary>
	/// 非同期で蓄積した標準エラー出力をエラーメッセージに付加する。
	/// BeginErrorReadLine により稼働中・終了後を問わず安全に内容を参照できる。
	/// </summary>
	/// <param name="baseMessage">基本エラーメッセージ</param>
	/// <returns>stderr の内容を付加したエラーメッセージ文字列</returns>
	private string ReadProcessError(string baseMessage)
	{
		string stderr;
		lock (_stderrBuffer)
			stderr = _stderrBuffer.ToString().Trim();

		return string.IsNullOrEmpty(stderr)
			? baseMessage
			: $"{baseMessage}\n--- Python エラー ---\n{stderr}";
	}

	/// <summary>
	/// Board の内部状態を JSON シリアライズ可能な int[8][8] 配列に変換する。
	/// 値の対応: 0=Empty, 1=Black, 2=White（PlayerColor の int 値と一致）。
	/// </summary>
	/// <param name="board">変換元の盤面</param>
	/// <returns>8×8 の int 配列（行優先）</returns>
	internal static int[][] SerializeBoard(Board board)
	{
		var grid = new int[Board.BoardSize][];
		for (int r = 0; r < Board.BoardSize; r++)
		{
			grid[r] = new int[Board.BoardSize];
			for (int c = 0; c < Board.BoardSize; c++)
				grid[r][c] = (int)board.GetPiece(r, c);
		}
		return grid;
	}

	/// <summary>プロセス起動ごとに探索を行わないよう結果をキャッシュする。</summary>
	private static readonly Lazy<string> _pythonExeCache = new(FindPythonExecutable);

	/// <summary>
	/// OS に応じて Python 3.x 実行ファイル名を自動検出する。
	/// Windows では py → python3 → python の順で試す。
	/// 非 Windows では python3 → python の順で試す。
	/// 結果は <see cref="_pythonExeCache"/> でプロセス生存期間中キャッシュされる。
	/// </summary>
	/// <returns>使用可能な Python 3.x 実行ファイルのフルパス（PATH 上の絶対パスに解決済み）</returns>
	/// <exception cref="InvalidOperationException">Python 3.x が見つからない場合</exception>
	internal static string FindPythonExecutable()
	{
		// Windows では py（Windows Python Launcher）が最も確実
		string[] candidates = OperatingSystem.IsWindows()
			? ["py", "python3", "python"]
			: ["python3", "python"];

		var pathVar = Environment.GetEnvironmentVariable("PATH");

		foreach (var name in candidates)
		{
			// 名前のみで起動すると Windows ではアプリのディレクトリやカレントディレクトリが
			// PATH より先に検索されうる（search path hijacking）。PATH 上の絶対パスに解決してから起動する。
			var exe = ResolveExecutableOnPath(name, pathVar);
			if (exe == null) continue;

			// "Python 3.x.y" のような出力が得られれば採用する
			var version = RunProbe(exe, "--version");
			if (version != null && ParsePythonMajorVersion(version) == 3)
				return ResolveInterpreter(exe);
		}
		throw new InvalidOperationException(
			"Python 3.8 以上が見つかりません。インストールされているか確認してください。");
	}

	/// <summary>
	/// 指定した実行ファイルが実際に使う Python 本体のパスを返す。調べられなければ <paramref name="exe"/> を返す。
	/// py ランチャーやシムを挟むと、終了時に中間の Python が先に消えて、その子孫を
	/// <see cref="Process.Kill(bool)"/> で辿れなくなるため、本体を直接起動する（Issue #274）。
	/// </summary>
	/// <param name="exe">Python を起動できる実行ファイルのパス</param>
	internal static string ResolveInterpreter(string exe)
	{
		var path = RunProbe(exe, "-c", "import sys; print(sys.executable)");
		return File.Exists(path) ? path : exe;
	}

	/// <summary>
	/// 実行ファイルを短時間だけ起動して出力を返す。起動できない・時間内に終わらない場合は null。
	/// </summary>
	private static string? RunProbe(string exe, params string[] arguments)
	{
		try
		{
			var probeInfo = new ProcessStartInfo
			{
				FileName = exe,
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
				StandardOutputEncoding = Encoding.UTF8,
			};
			foreach (var argument in arguments)
				probeInfo.ArgumentList.Add(argument);
			// 非 ASCII を含むインストール先でもパスが壊れないようにする
			probeInfo.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
			using var probe = Process.Start(probeInfo);
			if (probe == null) return null;

			// 同期 ReadToEnd は出力が閉じるまで戻らず時間制限が効かないため、非同期で読む。
			// stdout と stderr の両方に出力されることがある（Python 2 は stderr）
			var stdout = probe.StandardOutput.ReadToEndAsync();
			var stderr = probe.StandardError.ReadToEndAsync();
			// 終了待ちと読み取りを別々に数えると最悪で 2 倍待つため、期限を共有する
			var elapsed = Stopwatch.StartNew();
			if (!probe.WaitForExit(PythonProbeTimeoutMs))
			{
				try { probe.Kill(entireProcessTree: true); } catch { }
				return null;
			}

			// 終了しても、子孫がパイプを持ち続けると読み取りが完了しない
			var remainingMs = (int)Math.Max(0, PythonProbeTimeoutMs - elapsed.ElapsedMilliseconds);
			if (!Task.WhenAll(stdout, stderr).Wait(remainingMs))
				return null;

			return (string.IsNullOrWhiteSpace(stdout.Result) ? stderr.Result : stdout.Result).Trim();
		}
		catch
		{
			// 実行ファイルが存在しない場合など
			return null;
		}
	}

	/// <summary>
	/// 実行ファイル名を PATH 上のディレクトリから探し、見つかったフルパスを返す。
	/// 相対パス・空の PATH 要素は（カレントディレクトリ経由の乗っ取りを避けるため）無視する。
	/// Windows では <c>.exe</c> を補って検索する。
	/// </summary>
	/// <param name="name">実行ファイル名（拡張子なし。例: "py"）</param>
	/// <param name="pathVar">PATH 環境変数の値</param>
	/// <returns>見つかった絶対パス。見つからなければ null</returns>
	internal static string? ResolveExecutableOnPath(string name, string? pathVar)
	{
		if (string.IsNullOrEmpty(pathVar)) return null;

		var fileName = OperatingSystem.IsWindows() ? name + ".exe" : name;
		foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			if (!Path.IsPathRooted(dir)) continue;

			var candidate = Path.Combine(dir.Trim().Trim('"'), fileName);
			if (File.Exists(candidate)) return candidate;
		}
		return null;
	}

	/// <summary>
	/// "Python X.Y.Z" 形式の文字列からメジャーバージョン番号を取り出す。
	/// 解析できない場合は -1 を返す。
	/// </summary>
	internal static int ParsePythonMajorVersion(string output)
	{
		// 期待フォーマット: "Python 3.11.2" / "Python 2.7.18"
		if (!output.StartsWith("Python ", StringComparison.OrdinalIgnoreCase))
			return -1;

		var versionPart = output["Python ".Length..].Trim();
		var dot = versionPart.IndexOf('.');
		var majorStr = dot >= 0 ? versionPart[..dot] : versionPart;

		return int.TryParse(majorStr, out int major) ? major : -1;
	}

	/// <summary>
	/// Python プロセスを終了し、関連リソースを解放する。
	/// 二重呼び出しは安全に無視する。
	/// </summary>
	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;

		// stdin を閉じることで Python の for line in sys.stdin ループを終了させる
		try { _process.StandardInput.Close(); } catch { }

		// プロセスがまだ生きている場合は、子プロセスも含めて強制終了する
		// （起動の仕方によっては実体の Python が子になり、親だけ終了すると残るため）
		try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }

		_process.Dispose();
	}
}
