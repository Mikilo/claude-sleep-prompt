using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace SleepPrompt.Services;

/// <summary>
/// Drives an off-screen WebView2 (the real Chromium engine bundled with Windows' Evergreen runtime) to
/// satisfy Cloudflare's "Just a moment..." JS challenge that a bare <see cref="System.Net.Http.HttpClient"/>
/// can't pass, then runs an in-page <c>fetch()</c> for the usage JSON so cookies + earned clearance travel
/// with the request. Runs on its own STA thread with a private dispatcher, so callers may await it from any
/// thread (the headless probe path invokes it off the thread pool).
/// </summary>
internal static class WebViewQuotaFetcher
{
	private sealed record FetchEnvelope(int Status, string Body);

	/// <summary>Fetches <paramref name="apiUrl"/> through a hidden Chromium, injecting <paramref name="jar"/>'s
	/// cookies first. Returns the response body on HTTP 200; throws otherwise.</summary>
	public static Task<string> FetchAsync(string apiUrl, CookieJar jar, CancellationToken ct)
	{
		var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

		var thread = new Thread(() =>
		{
			try
			{
				SynchronizationContext.SetSynchronizationContext(
					new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
				_ = RunAsync(apiUrl, jar, ct, tcs);
				Dispatcher.Run();
			}
			catch (Exception ex)
			{
				tcs.TrySetException(ex);
			}
		})
		{ IsBackground = true };
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();

		return tcs.Task;
	}

	private static async Task RunAsync(string apiUrl, CookieJar jar, CancellationToken ct, TaskCompletionSource<string> tcs)
	{
		Window? window = null;
		try
		{
			var userData = Path.Combine(AppPaths.DataDir, "WebView2");
			Directory.CreateDirectory(userData);
			var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userData);

			var web = new WebView2();
			// A 1px off-screen host window gives CoreWebView2 the HWND it needs without anything visible.
			window = new Window
			{
				Width = 1,
				Height = 1,
				Left = -32000,
				Top = -32000,
				WindowStyle = WindowStyle.None,
				ShowInTaskbar = false,
				ShowActivated = false,
				Content = web,
			};
			window.Show();

			await web.EnsureCoreWebView2Async(env);
			var core = web.CoreWebView2;

			// Inject the browser's claude.ai cookies (sessionKey is the auth that the API needs once past Cloudflare).
			foreach (var (name, value) in jar.Cookies)
				core.CookieManager.AddOrUpdateCookie(core.CookieManager.CreateCookie(name, value, ".claude.ai", "/"));

			var origin = new Uri(apiUrl).GetLeftPart(UriPartial.Authority);

			// 1) Land on the origin so Cloudflare's challenge (if served) runs and clears for this engine.
			var navigated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
			void OnNav(object? s, CoreWebView2NavigationCompletedEventArgs e) => navigated.TrySetResult(e.IsSuccess);
			core.NavigationCompleted += OnNav;
			core.Navigate($"{origin}/settings/usage");
			await navigated.Task.WaitAsync(ct);
			core.NavigationCompleted -= OnNav;

			// 2) Wait out the interstitial: poll the title until it's no longer "Just a moment...".
			var deadline = DateTime.UtcNow.AddSeconds(30);
			while (DateTime.UtcNow < deadline)
			{
				ct.ThrowIfCancellationRequested();
				var title = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("document.title")) ?? "";
				if (title.Length > 0 && !title.Contains("Just a moment", StringComparison.OrdinalIgnoreCase))
					break;
				await Task.Delay(500, ct);
			}

			// 3) Fetch from inside the cleared origin. ExecuteScriptAsync doesn't await promises, so the script
			//    posts its result back via chrome.webview.postMessage and we listen for it.
			var message = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
			void OnMsg(object? s, CoreWebView2WebMessageReceivedEventArgs e) => message.TrySetResult(e.TryGetWebMessageAsString());
			core.WebMessageReceived += OnMsg;

			var urlLiteral = JsonSerializer.Serialize(apiUrl);
			await core.ExecuteScriptAsync(
				$"fetch({urlLiteral},{{credentials:'include',headers:{{'anthropic-client-platform':'web_claude_ai'}}}})"
				+ ".then(r=>r.text().then(t=>window.chrome.webview.postMessage(JSON.stringify({Status:r.status,Body:t}))))"
				+ ".catch(e=>window.chrome.webview.postMessage(JSON.stringify({Status:-1,Body:String(e)})));");

			var envelopeJson = await message.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
			core.WebMessageReceived -= OnMsg;

			var envelope = JsonSerializer.Deserialize<FetchEnvelope>(envelopeJson)
				?? throw new InvalidOperationException("WebView2 returned an unreadable fetch result.");

			if (envelope.Status != 200)
				throw new InvalidOperationException(
					$"claude.ai usage returned {envelope.Status} via WebView2 ({jar.Source} cookies). "
					+ $"Body: {(envelope.Body.Length > 400 ? envelope.Body[..400] : envelope.Body)}");

			tcs.TrySetResult(envelope.Body);
		}
		catch (Exception ex)
		{
			tcs.TrySetException(ex);
		}
		finally
		{
			window?.Close();
			Dispatcher.CurrentDispatcher.InvokeShutdown();
		}
	}
}
