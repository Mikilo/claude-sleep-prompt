using SleepPrompt.Services;
using SleepPrompt.ViewModels;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SleepPrompt;

public partial class App : Application
{
	private const string SingleInstanceMutexName = "SleepPrompt.SingleInstance.v1";

	private Mutex? _instanceMutex;
	private System.Windows.Forms.NotifyIcon? _tray;
	private TaskStoreService? _store;
	private TaskSchedulerService? _scheduler;
	private ClaudeQuotaService? _quota;
	private MainWindow? _window;

	protected override void OnStartup(StartupEventArgs e)
	{
		base.OnStartup(e);

		// Headless diagnostic: fetch the live quota and write it to Data/quota-probe.json, then exit.
		// Useful for confirming the cookie/API path and capturing the real five_hour JSON shape.
		if (e.Args.Contains("--probe-quota"))
		{
			ProbeQuotaAndExit();
			return;
		}

		_instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isNew);
		if (!isNew)
		{
			MessageBox.Show("Sleep Prompt is already running (see the system tray).", "Sleep Prompt",
				MessageBoxButton.OK, MessageBoxImage.Information);
			Shutdown();
			return;
		}

		DispatcherUnhandledException += OnUnhandledException;

		// Compose services.
		var settings = AppSettings.Load();

		_store = new TaskStoreService();
		_store.LoadFromDisk();
		_quota = new ClaudeQuotaService(settings);

		var quota = _quota;
		var sessions = new ClaudeSessionService(settings);
		var journal = new JournalService();
		var exec = new ClaudeExecutionService(settings, journal, sessions);
		_scheduler = new TaskSchedulerService(_store, quota, exec, journal, settings);

		var vm = new MainViewModel(_store, _scheduler, quota, sessions, journal, settings);

		_window = new MainWindow { DataContext = vm };
		_window.Closed += (_, _) => ExitApp();

		BuildTray(vm);

		_scheduler.Start();

		// --hide (debug/verification): do not show the window immediately.
		if (!e.Args.Contains("--hide"))
			ShowWindow();

		// --snapshot (debug/verification): render the main views to Data/ui-*.png and exit.
		if (e.Args.Contains("--snapshot"))
			_ = SnapshotAndExitAsync(vm);
	}

	private async Task SnapshotAndExitAsync(MainViewModel vm)
	{
		ShowWindow();
		await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

		vm.SelectedTask = vm.Tasks.FirstOrDefault();
		await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
		SaveWindowPng("ui-editor.png");

		vm.ShowTimelineCommand.Execute(null);
		await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
		SaveWindowPng("ui-timeline.png");

		vm.ShowJournalCommand.Execute(null);
		await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
		SaveWindowPng("ui-journal.png");

		ExitApp();
	}

	private void SaveWindowPng(string fileName)
	{
		if (_window is null)
			return;

		var bmp = new RenderTargetBitmap(
			(int)_window.ActualWidth, (int)_window.ActualHeight, 96, 96,
			System.Windows.Media.PixelFormats.Pbgra32);
		bmp.Render(_window);

		var encoder = new PngBitmapEncoder();
		encoder.Frames.Add(BitmapFrame.Create(bmp));
		AppPaths.EnsureDataDir();

		using var fs = System.IO.File.Create(System.IO.Path.Combine(AppPaths.DataDir, fileName));
		encoder.Save(fs);
	}

	private void BuildTray(MainViewModel vm)
	{
		var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/tray.ico"))!.Stream;

		_tray = new System.Windows.Forms.NotifyIcon
		{
			Text = "Sleep Prompt",
			Icon = new System.Drawing.Icon(iconStream),
			Visible = true,
		};
		_tray.MouseClick += (_, e) =>
		{
			if (e.Button == System.Windows.Forms.MouseButtons.Left)
				ToggleWindow();
		};

		var menu = new System.Windows.Forms.ContextMenuStrip();
		menu.Items.Add("Open", null, (_, _) => ShowWindow());
		menu.Items.Add("Run tasks now", null, async (_, _) => await _scheduler!.RunDueNowAsync());
		menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
		menu.Items.Add("Quit", null, (_, _) => ExitApp());

		_tray.ContextMenuStrip = menu;
	}

	private void ToggleWindow()
	{
		if (_window is null)
			return;
		if (_window.IsVisible)
			_window.Hide();
		else
			ShowWindow();
	}

	private void ShowWindow()
	{
		if (_window is null)
			return;
		_window.Show();
		if (_window.WindowState == WindowState.Minimized)
			_window.WindowState = WindowState.Normal;
		_window.Activate();
	}

	private bool _exiting;
	private void ExitApp()
	{
		if (_exiting)
			return;
		_exiting = true;
		if (_window is not null)
		{
			_window.AllowClose = true;
			_window.Close();
		}
		_scheduler?.Stop();
		_quota?.Dispose();
		_tray?.Dispose();
		_store?.Dispose();
		Shutdown();
	}

	private void ProbeQuotaAndExit()
	{
		var settings = AppSettings.Load();
		var quota = new ClaudeQuotaService(settings);
		object result;

		try
		{
			// Run off the UI thread: blocking on an awaited HttpClient call on the WPF dispatcher would deadlock.
			var snap = Task.Run(() => quota.GetAsync()).GetAwaiter().GetResult();
			result = new { ok = true, snap.FiveHourUtilizationPercent, snap.FiveHourResetsAt, snap.RemainingMinutes, snap.RawJson };
		}
		catch (Exception ex)
		{
			result = new { ok = false, error = ex.Message };
		}

		AppPaths.EnsureDataDir();
		System.IO.File.WriteAllText(
			System.IO.Path.Combine(AppPaths.DataDir, "quota-probe.json"),
			System.Text.Json.JsonSerializer.Serialize(result, JsonConfig.Options));
		Shutdown();
	}

	private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
	{
		MessageBox.Show(e.Exception.ToString(), "Sleep Prompt — unexpected error",
			MessageBoxButton.OK, MessageBoxImage.Error);
		e.Handled = true;
	}

	protected override void OnExit(ExitEventArgs e)
	{
		_quota?.Dispose();
		_tray?.Dispose();
		_store?.Dispose();
		_instanceMutex?.Dispose();
		base.OnExit(e);
	}
}
