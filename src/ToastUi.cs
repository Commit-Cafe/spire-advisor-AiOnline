using System.Diagnostics;
using Godot;
using MegaCrit.Sts2.Core.Nodes;

namespace SpireAdvisorAiOnline;

/// <summary>
/// 两行提示文字：切换开关后顶部居中短暂出现的 toast（"选路推荐：开 / 关"），
/// 以及地图上底部居中常驻的一行（关闭时告诉你怎么打开，打开后在等推理结果时显示状态）。
/// </summary>
internal static class ToastUi
{
	private const double VisibleSeconds = 2.0;

	private static CanvasLayer? _layer;

	private static Label? _toast;

	private static Label? _reminder;

	/// <summary>
	/// toast 到这个时刻收起来（Stopwatch 计时）。按时刻判断而不是累加帧间隔：
	/// 收起的检查有两个每帧调用点（对局里的 NRun._Process、SpireAdvisor 的 AutoPlay.Tick），累加会把时间扣两遍。
	/// </summary>
	private static long _hideAt;

	private static string? _lastReminder;

	internal static void Show(string text)
	{
		try
		{
			EnsureCreated();
			if (_toast != null)
			{
				_toast.Text = text;
				_toast.Visible = true;
				_hideAt = Stopwatch.GetTimestamp() + (long)(VisibleSeconds * Stopwatch.Frequency);
			}
		}
		catch (Exception exception)
		{
			ModLog.Warn("提示文字显示不了：" + exception.Message);
		}
	}

	/// <summary>地图上常驻的那一行。传 null 收起来。</summary>
	internal static void ShowReminder(string? text)
	{
		// 每帧都会被调用，文字没变就什么都不做
		if (_reminder == null && text == null || text == _lastReminder)
		{
			return;
		}
		try
		{
			EnsureCreated();
			if (_reminder != null)
			{
				_lastReminder = text;
				_reminder.Text = text ?? string.Empty;
				_reminder.Visible = text != null;
			}
		}
		catch (Exception exception)
		{
			ModLog.WarnOnce("reminder-ui", "地图提示显示不了：" + exception.Message);
		}
	}

	/// <summary>每帧调用：toast 到点收起来。对局里由 NRun._Process 调，主菜单和大厅里没有 NRun，由 AutoPlayScope 调。</summary>
	internal static void Tick()
	{
		if (_toast == null || !GodotObject.IsInstanceValid(_toast) || !_toast.Visible)
		{
			return;
		}
		if (Stopwatch.GetTimestamp() < _hideAt)
		{
			return;
		}
		_toast.Visible = false;
	}

	private static void EnsureCreated()
	{
		NGame? instance = NGame.Instance;
		if (instance == null || !GodotObject.IsInstanceValid(instance) || (_layer != null && GodotObject.IsInstanceValid(_layer)
			&& _toast != null && GodotObject.IsInstanceValid(_toast) && _reminder != null && GodotObject.IsInstanceValid(_reminder)))
		{
			return;
		}
		_layer = new CanvasLayer
		{
			Name = "SpireAdvisorAiOnlineToastLayer",
			Layer = 100
		};
		_lastReminder = null;
		float width = instance.GetViewport().GetVisibleRect().Size.X;
		// 顶栏正下方居中。左侧有队伍列表和遗物，v0.1.0 的 (300, 88) 会压在遗物图标上
		_toast = CreateLabel(width, 84f, 20, new Color(0.96f, 0.91f, 0.76f));
		// 地图底部居中，避开左下角的画笔工具和右下角的分享
		_reminder = CreateLabel(width, 984f, 18, new Color(0.86f, 0.83f, 0.72f, 0.9f));
		_reminder.Visible = false;
		_layer.AddChild(_toast, forceReadableName: false, Node.InternalMode.Disabled);
		_layer.AddChild(_reminder, forceReadableName: false, Node.InternalMode.Disabled);
		instance.AddChild(_layer, forceReadableName: false, Node.InternalMode.Disabled);
	}

	private static Label CreateLabel(float width, float y, int fontSize, Color color)
	{
		Label label = new Label
		{
			Position = new Vector2(0f, y),
			CustomMinimumSize = new Vector2(width, 0f),
			HorizontalAlignment = HorizontalAlignment.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			Text = string.Empty
		};
		label.AddThemeFontSizeOverride("font_size", fontSize);
		label.AddThemeColorOverride("font_color", color);
		label.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.9f));
		label.AddThemeConstantOverride("outline_size", 6);
		return label;
	}
}
