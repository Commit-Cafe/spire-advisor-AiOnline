using System.Text;

namespace SpireAdvisorAiOnline;

/// <summary>
/// 模组日志：写到 %LOCALAPPDATA%\SpireAdvisorAiOnline\SpireAdvisorAiOnline.log，
/// 同时打印到游戏自己的日志（godot.log）。每几秒一条的性能统计只进文件，不刷游戏日志。
/// </summary>
internal static class ModLog
{
	private static readonly object Gate = new object();

	private static readonly HashSet<string> Warned = new HashSet<string>();

	private static StreamWriter? _writer;

	private static bool _tried;

	public static void Init()
	{
		if (_tried)
		{
			return;
		}
		_tried = true;
		try
		{
			string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpireAdvisorAiOnline");
			Directory.CreateDirectory(dir);
			_writer = new StreamWriter(
				new FileStream(Path.Combine(dir, "SpireAdvisorAiOnline.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
				new UTF8Encoding(false))
			{
				AutoFlush = true
			};
		}
		catch (Exception exception)
		{
			_writer = null;
			Console.Error.WriteLine("SpireAdvisorAiOnline log init failed: " + exception.Message);
		}
	}

	public static void Info(string message)
	{
		Write("INFO", message, null, true);
	}

	public static void Warn(string message)
	{
		Write("WARN", message, null, true);
	}

	public static void Error(string message, Exception? exception = null)
	{
		Write("ERROR", message, exception, true);
	}

	/// <summary>同一种警告只记一次。给每帧都可能走到的代码用，免得一出问题日志被刷满。</summary>
	public static void WarnOnce(string key, string message)
	{
		if (!Remember(key))
		{
			return;
		}
		Write("WARN", message, null, true);
	}

	/// <summary>同一种错误只记一次，理由同 <see cref="WarnOnce"/>。</summary>
	public static void ErrorOnce(string key, string message, Exception? exception = null)
	{
		if (!Remember(key))
		{
			return;
		}
		Write("ERROR", message, exception, true);
	}

	/// <summary>性能统计这类定期出现的行：只写文件。</summary>
	internal static void Perf(string message)
	{
		Write("INFO", message, null, false);
	}

	private static bool Remember(string key)
	{
		lock (Warned)
		{
			return Warned.Add(key);
		}
	}

	private static void Write(string level, string message, Exception? exception, bool echoToGameLog)
	{
		string text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}";
		if (exception != null)
		{
			text = text + Environment.NewLine + exception;
		}
		if (echoToGameLog)
		{
			try
			{
				Godot.GD.Print("[SpireAdvisorAiOnline] " + level + ": " + message);
				if (exception != null)
				{
					Godot.GD.PrintErr(exception.ToString());
				}
			}
			catch
			{
				// 引擎还没起来（离线验证）时 Godot.GD.Print 会抛，文件日志仍然可用
			}
		}
		StreamWriter? writer = _writer;
		if (writer == null)
		{
			return;
		}
		lock (Gate)
		{
			try
			{
				writer.WriteLine(text);
			}
			catch
			{
				// 日志写失败不能影响游戏
			}
		}
	}
}
