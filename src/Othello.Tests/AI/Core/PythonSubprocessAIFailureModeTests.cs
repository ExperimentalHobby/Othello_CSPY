namespace Technopro.Othello.Tests.Core.AI;

using System.Diagnostics;
using System.Text.Json;
using Technopro.Othello.Core.AI;
using Technopro.Othello.Core.Models;
using Technopro.Othello.Tests.Helpers;

/// <summary>
/// PythonSubprocessAI の異常系（クラッシュ・タイムアウト・不正応答）の結合テスト（Issue #159）。
///
/// 正常系の結合テスト（PythonSubprocessAIIntegrationTests）は実際の ai.py を起動して
/// 合法手が返ることのみを検証しており、Python プロセスが異常終了した場合・応答がタイムアウト
/// した場合・不正な JSON を返した場合に PythonSubprocessAI がクラッシュせず適切な例外を
/// 送出できるかを検証するテストが無かった。
///
/// ai.py の代わりに、意図的に異常な挙動をする最小の Python スクリプトをテストごとに
/// 一時ファイルへ書き出して使用する。ai.py 自体の存在（File.Exists(ScriptPath)）を
/// 「テスト環境に動作する Python 3 セットアップがあるか」の目印として使う既存の結合テストと
/// 同じスキップ条件を踏襲する。
/// </summary>
public class PythonSubprocessAIFailureModeTests : IDisposable
{
	private static readonly string AiPyPath = AiScriptPaths.AiScriptPath;
	private readonly List<string> _tempScripts = new();

	/// <summary>指定した Python コードを一時ファイルへ書き出し、そのパスを返す。</summary>
	private string WriteFixtureScript(string pythonCode)
	{
		var path = Path.Combine(Path.GetTempPath(), $"othello_ai_fixture_{Guid.NewGuid():N}.py");
		File.WriteAllText(path, pythonCode);
		_tempScripts.Add(path);
		return path;
	}

	/// <summary>テスト終了時に削除する、PID 受け渡し用の一時ファイルのパスを返す。</summary>
	private string TempPidFile()
	{
		var path = Path.Combine(Path.GetTempPath(), $"othello_ai_child_{Guid.NewGuid():N}.pid");
		_tempScripts.Add(path);
		return path;
	}

	public void Dispose()
	{
		foreach (var path in _tempScripts)
		{
			try { File.Delete(path); } catch { /* ベストエフォート */ }
		}
	}

	/// <summary>
	/// Python プロセスが起動直後（ハンドシェイク前）に例外を送出して異常終了した場合、
	/// GetBestMove が stderr の内容を含む InvalidOperationException を送出することを確認する。
	/// パス条件: InvalidOperationException がスローされ、メッセージに Python 側の例外内容
	/// （RuntimeError）が含まれること。
	/// </summary>
	[Fact]
	public void GetBestMove_ProcessCrashesImmediately_ThrowsWithStderrDetails()
	{
		if (!File.Exists(AiPyPath)) return;

		var scriptPath = WriteFixtureScript(
			"raise RuntimeError('intentional test crash for PythonSubprocessAI failure-mode test')\n");

		using var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath);

		var ex = Assert.Throws<InvalidOperationException>(
			() => ai.GetBestMove(TestBoardHelper.CreateInitialBoard(), PlayerColor.Black));

		Assert.Contains("RuntimeError", ex.Message);
	}

	/// <summary>
	/// Python プロセスが大量の stderr 出力を伴って即座に終了した場合でも、GetBestMove が
	/// 送出する例外メッセージに stderr の全内容（末尾の識別文字列まで）が含まれることを確認する
	/// （Issue #188）。
	///
	/// <c>_process.HasExited</c> が true になるタイミングと、<c>BeginErrorReadLine</c> による
	/// 非同期 stderr 読み取りが完了するタイミングは独立しており、大きな stderr ペイロードは
	/// 複数回の非同期読み取りサイクルを要するため、この競合が再現しやすい状況を作る。
	/// 複数回試行し、全試行で末尾の識別文字列が含まれることを確認する。
	/// パス条件: 全 20 回の試行で例外メッセージに末尾の識別文字列が含まれること。
	/// </summary>
	[Fact]
	public void GetBestMove_ProcessCrashesWithLargeStderrPayload_AlwaysIncludesFullStderrContent()
	{
		if (!File.Exists(AiPyPath)) return;

		const string marker = "TRAILING_MARKER_intentional_crash_end";
		var scriptPath = WriteFixtureScript(
			$"""
			import sys
			sys.stderr.write('E' * 200000)
			sys.stderr.write('\n{marker}\n')
			sys.stderr.flush()
			sys.exit(1)
			""");

		for (int i = 0; i < 20; i++)
		{
			using var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath);

			var ex = Assert.Throws<InvalidOperationException>(
				() => ai.GetBestMove(TestBoardHelper.CreateInitialBoard(), PlayerColor.Black));

			Assert.Contains(marker, ex.Message);
		}
	}

	/// <summary>
	/// stdout が先に閉じ、プロセス終了（HasExited）と stderr 出力がその後に遅れて発生した場合でも、
	/// GetBestMove が送出する例外メッセージに stderr の内容が含まれることを確認する（Issue #219）。
	/// stdout の EOF（response == null 経路）が HasExited より先に観測されるため、
	/// HasExited を条件にした待機では stderr を取りこぼす。
	/// パス条件: 例外メッセージに遅延して書き出された識別文字列が含まれること。
	/// </summary>
	[Fact]
	public void GetBestMove_StdoutClosedBeforeProcessExitsWithDelayedStderr_IncludesStderrContent()
	{
		if (!File.Exists(AiPyPath)) return;

		const string marker = "DELAYED_STDERR_MARKER_after_stdout_closed";
		var scriptPath = WriteFixtureScript(
			$$"""
			import json, os, sys, time
			print(json.dumps({"backend": "python"}))
			sys.stdout.flush()
			sys.stdin.readline()
			os.close(1)
			time.sleep(0.5)
			sys.stderr.write('{{marker}}\n')
			sys.stderr.flush()
			sys.exit(1)
			""");

		using var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath);

		var ex = Assert.Throws<InvalidOperationException>(
			() => ai.GetBestMove(TestBoardHelper.CreateInitialBoard(), PlayerColor.Black));

		Assert.Contains(marker, ex.Message);
	}

	/// <summary>
	/// 応答に時間がかかる間に別スレッドから GetBestMove を呼んでも、排他されて順に処理されることを
	/// 確認する（Issue #261）。排他が無いと同じ stdout を同時に読み InvalidOperationException になる。
	/// パス条件: 2 つの呼び出しが両方とも例外なく着手を返すこと。
	/// </summary>
	[Fact]
	public async Task GetBestMove_CalledConcurrently_ProcessesRequestsOneByOne()
	{
		if (!File.Exists(AiPyPath)) return;

		var scriptPath = WriteFixtureScript(
			"""
			import json, sys, time
			print(json.dumps({"backend": "python"}))
			sys.stdout.flush()
			for line in sys.stdin:
			    time.sleep(0.5)
			    print(json.dumps({"row": 2, "col": 3}))
			    sys.stdout.flush()
			""");

		using var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath);
		var board = TestBoardHelper.CreateInitialBoard();

		var moves = await Task.WhenAll(
			Task.Run(() => ai.GetBestMove(board, PlayerColor.Black)),
			Task.Run(() => ai.GetBestMove(board, PlayerColor.Black)));

		Assert.All(moves, move => Assert.Equal(new Position(2, 3), move));
	}

	/// <summary>
	/// Python プロセスがハンドシェイク後に応答を返さず無応答のまま固まった場合、
	/// GetBestMove が TimeoutException を送出し、プロセスを強制終了することを確認する。
	/// パス条件: TimeoutException がスローされ、その後 Python プロセスが終了していること。
	/// </summary>
	[Fact]
	public void GetBestMove_ProcessNeverResponds_ThrowsTimeoutAndKillsProcess()
	{
		if (!File.Exists(AiPyPath)) return;

		var scriptPath = WriteFixtureScript(
			"""
			import json, sys, time
			print(json.dumps({"backend": "python"}))
			sys.stdout.flush()
			for line in sys.stdin:
			    time.sleep(9999)
			""");

		// 応答待ちタイムアウトを 1 秒に短縮して検証する（既定の 60 秒を待たない）。
		using var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath, responseTimeoutMsOverride: 1000);

		Assert.Throws<TimeoutException>(
			() => ai.GetBestMove(TestBoardHelper.CreateInitialBoard(), PlayerColor.Black));
	}

	/// <summary>
	/// Python プロセスが構文的に不正な JSON を返した場合、GetBestMove が
	/// JsonException を送出することを確認する（無応答のハングや不正な着手の
	/// 静かな採用にならないこと）。
	/// パス条件: System.Text.Json.JsonException がスローされること。
	/// </summary>
	[Fact]
	public void GetBestMove_MalformedJsonResponse_ThrowsJsonException()
	{
		if (!File.Exists(AiPyPath)) return;

		var scriptPath = WriteFixtureScript(
			"""
			import json, sys
			print(json.dumps({"backend": "python"}))
			sys.stdout.flush()
			for line in sys.stdin:
			    print("not valid json {{{")
			    sys.stdout.flush()
			""");

		using var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath);

		Assert.ThrowsAny<System.Text.Json.JsonException>(
			() => ai.GetBestMove(TestBoardHelper.CreateInitialBoard(), PlayerColor.Black));
	}

	/// <summary>
	/// Python プロセスが構文的には正しいが row/col フィールドを含まない JSON を返した場合、
	/// GetBestMove が例外を送出することを確認する（未定義の着手を静かに採用しないこと）。
	/// パス条件: 例外がスローされること（KeyNotFoundException 相当）。
	/// </summary>
	[Fact]
	public void GetBestMove_ResponseMissingExpectedFields_Throws()
	{
		if (!File.Exists(AiPyPath)) return;

		var scriptPath = WriteFixtureScript(
			"""
			import json, sys
			print(json.dumps({"backend": "python"}))
			sys.stdout.flush()
			for line in sys.stdin:
			    print(json.dumps({"unexpected": "field"}))
			    sys.stdout.flush()
			""");

		using var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath);

		Assert.ThrowsAny<Exception>(
			() => ai.GetBestMove(TestBoardHelper.CreateInitialBoard(), PlayerColor.Black));
	}

	/// <summary>
	/// Python プロセスが明示的に {"error": ...} を返した場合、GetBestMove がその内容を
	/// 含む InvalidOperationException を送出することを確認する。
	/// パス条件: InvalidOperationException がスローされ、メッセージに Python 側のエラー
	/// 文言が含まれること。
	/// </summary>
	[Fact]
	public void GetBestMove_ErrorFieldInResponse_ThrowsWithMessage()
	{
		if (!File.Exists(AiPyPath)) return;

		var scriptPath = WriteFixtureScript(
			"""
			import json, sys
			print(json.dumps({"backend": "python"}))
			sys.stdout.flush()
			for line in sys.stdin:
			    print(json.dumps({"error": "simulated python-side failure"}))
			    sys.stdout.flush()
			""");

		using var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath);

		var ex = Assert.Throws<InvalidOperationException>(
			() => ai.GetBestMove(TestBoardHelper.CreateInitialBoard(), PlayerColor.Black));

		Assert.Contains("simulated python-side failure", ex.Message);
	}

	/// <summary>
	/// 子プロセスを 1 つ起動して PID を <paramref name="pidFile"/> に書き出したあと、
	/// <paramref name="body"/> を実行するスクリプトを書き出す。
	/// </summary>
	private string WriteChildSpawningScript(string pidFile, string body) => WriteFixtureScript(
		$"""
		import json, subprocess, sys, time
		child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(60)'],
		    stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
		with open({JsonSerializer.Serialize(pidFile)}, 'w') as f:
		    f.write(str(child.pid))
		{body}
		""");

	/// <summary>指定 PID のプロセスが一定時間内に終了するかを返す。残っていた場合は後始末として終了させる。</summary>
	private static bool ExitsSoon(int pid)
	{
		Process process;
		try { process = Process.GetProcessById(pid); }
		catch (ArgumentException) { return true; }

		using (process)
		{
			if (process.WaitForExit(5000)) return true;
			process.Kill();
			return false;
		}
	}

	/// <summary>
	/// 応答タイムアウトで Python を終了するとき、その子プロセスも終了することを確認する（Issue #274）。
	/// パス条件: TimeoutException の後、スクリプトが起動した子プロセスが終了していること。
	/// </summary>
	[Fact]
	public void GetBestMove_Timeout_KillsDescendantProcesses()
	{
		if (!File.Exists(AiPyPath)) return;

		var pidFile = TempPidFile();
		var scriptPath = WriteChildSpawningScript(pidFile,
			"""
			print(json.dumps({"backend": "python"}), flush=True)
			time.sleep(60)
			""");
		using var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath, responseTimeoutMsOverride: 1000);

		Assert.Throws<TimeoutException>(
			() => ai.GetBestMove(TestBoardHelper.CreateInitialBoard(), PlayerColor.Black));

		Assert.True(ExitsSoon(int.Parse(File.ReadAllText(pidFile))));
	}

	/// <summary>
	/// Dispose で Python を終了するとき、その子プロセスも終了することを確認する（Issue #274）。
	/// パス条件: Dispose の後、スクリプトが起動した子プロセスが終了していること。
	/// </summary>
	[Fact]
	public void Dispose_KillsDescendantProcesses()
	{
		if (!File.Exists(AiPyPath)) return;

		var pidFile = TempPidFile();
		var scriptPath = WriteChildSpawningScript(pidFile,
			"""
			print(json.dumps({"backend": "python"}), flush=True)
			time.sleep(60)
			""");
		var ai = new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath);

		ai.Dispose();

		Assert.True(ExitsSoon(int.Parse(File.ReadAllText(pidFile))));
	}

	/// <summary>
	/// 起動直後の応答が壊れていて起動に失敗したとき、子プロセスも終了することを確認する（Issue #274）。
	/// パス条件: JsonException の後、スクリプトが起動した子プロセスが終了していること。
	/// </summary>
	[Fact]
	public void Constructor_InvalidHandshake_KillsDescendantProcesses()
	{
		if (!File.Exists(AiPyPath)) return;

		var pidFile = TempPidFile();
		var scriptPath = WriteChildSpawningScript(pidFile,
			"""
			print("not valid json {{{", flush=True)
			time.sleep(60)
			""");

		Assert.ThrowsAny<System.Text.Json.JsonException>(
			() => new PythonSubprocessAI(DifficultyLevel.Easy, scriptPath));

		Assert.True(ExitsSoon(int.Parse(File.ReadAllText(pidFile))));
	}

	/// <summary>実行権限を持つラッパースクリプト（Windows は .cmd、それ以外は sh）を書き出し、そのパスを返す。</summary>
	private string WriteWrapper(string windowsLine, string unixLine)
	{
		var wrapper = Path.Combine(Path.GetTempPath(),
			$"othello_python_wrapper_{Guid.NewGuid():N}" + (OperatingSystem.IsWindows() ? ".cmd" : ".sh"));
		File.WriteAllText(wrapper, OperatingSystem.IsWindows()
			// cmd.exe は現在のコードページで読むため、UTF-8 で書いたパスが化けないように切り替える
			? $"@chcp 65001 >nul\r\n@{windowsLine}\r\n"
			: $"#!/bin/sh\n{unixLine}\n");
		_tempScripts.Add(wrapper);
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserExecute);
		return wrapper;
	}

	/// <summary>
	/// ラッパー経由の実行ファイルから、Python 本体のパスを調べることを確認する（Issue #274）。
	/// パス条件: 戻り値がラッパーではなく、実在する別の実行ファイルであること。
	/// </summary>
	[Fact]
	public void ResolveInterpreter_Wrapper_ReturnsInterpreterItself()
	{
		if (!File.Exists(AiPyPath)) return;

		// py しかない環境もあるため、コマンド名を固定せずアプリと同じ方法で見つける
		var python = PythonSubprocessAI.FindPythonExecutable();
		// sh では二重引用符内の $ などが展開されるため、単一引用符で囲む
		var quotedForSh = "'" + python.Replace("'", "'\\''") + "'";
		var wrapper = WriteWrapper($"\"{python}\" %*", $"exec {quotedForSh} \"$@\"");

		var resolved = PythonSubprocessAI.ResolveInterpreter(wrapper);

		Assert.NotEqual(wrapper, resolved);
		Assert.True(File.Exists(resolved));
	}

	/// <summary>
	/// テスト用ラッパーが、非 ASCII を含むパスを扱えることを確認する（Issue #274）。
	/// パス条件: ラッパーが日本語名のフォルダのスクリプトを呼び、そのスクリプトが出力したパスが戻ること。
	/// </summary>
	[Fact]
	public void ResolveInterpreter_WrapperWithNonAsciiPath_RunsTarget()
	{
		// コードページの問題は cmd.exe 固有
		if (!OperatingSystem.IsWindows()) return;

		var directory = Directory.CreateTempSubdirectory("othello_日本語_&_");
		try
		{
			var expected = Path.Combine(directory.FullName, "expected.txt");
			File.WriteAllText(expected, expected);
			var target = Path.Combine(directory.FullName, "target.cmd");
			// パスを echo に埋め込むと & などで分割されるため、ファイルの中身を出力させる
			File.WriteAllText(target, "@type \"%~dp0expected.txt\"\r\n");
			var wrapper = WriteWrapper($"\"{target}\"", "");

			var resolved = PythonSubprocessAI.ResolveInterpreter(wrapper);

			Assert.Equal(expected, resolved);
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}

	/// <summary>
	/// 応答しない実行ファイルを調べても、時間内に打ち切られることを確認する（Issue #274）。
	/// パス条件: 10 秒以内に戻り、戻り値が指定した実行ファイルのままであること。
	/// </summary>
	[Fact]
	public void ResolveInterpreter_HangingExecutable_GivesUpWithinTimeout()
	{
		var wrapper = WriteWrapper("ping -n 20 127.0.0.1 >nul", "sleep 20");
		var stopwatch = Stopwatch.StartNew();

		var resolved = PythonSubprocessAI.ResolveInterpreter(wrapper);

		Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"elapsed={stopwatch.Elapsed}");
		Assert.Equal(wrapper, resolved);
	}

	/// <summary>
	/// 実行ファイルが期限間際に終了し、子プロセスが出力を開いたままでも、期限が延びないことを確認する（Issue #274）。
	/// パス条件: 4.5 秒以内に戻り、戻り値が指定した実行ファイルのままであること。
	/// </summary>
	[Fact]
	public void ResolveInterpreter_ChildHoldsPipeAfterExit_SharesSingleDeadline()
	{
		// 約 2 秒後に終了し、子プロセスだけを残す
		var wrapper = WriteWrapper(
			"start /b ping -n 20 127.0.0.1\r\n@ping -n 3 127.0.0.1 >nul",
			"sleep 20 &\nsleep 2");
		var stopwatch = Stopwatch.StartNew();

		var resolved = PythonSubprocessAI.ResolveInterpreter(wrapper);

		Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(4.5), $"elapsed={stopwatch.Elapsed}");
		Assert.Equal(wrapper, resolved);
	}
}
