using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SleepPrompt.Services;

/// <summary>Raised when no claude.ai sessionKey can be found in any supported browser or manual setting.</summary>
public sealed class SessionKeyNotFoundException(string message) : Exception(message);

/// <summary>All claude.ai cookies read from a single browser source, kept together so Cloudflare's
/// bot-clearance cookies (<c>cf_clearance</c>/<c>__cf_bm</c>) stay paired with the session that minted them.</summary>
public sealed record CookieJar(string Source, IReadOnlyDictionary<string, string> Cookies);

/// <summary>
/// Reads the claude.ai <c>sessionKey</c> and <c>lastActiveOrg</c> cookies from the user's browsers.
/// Firefox stores cookies in plaintext sqlite; Chromium browsers (Chrome, Edge) encrypt
/// the value with AES-256-GCM under a DPAPI-protected key in their <c>Local State</c> file.
/// Resolution order: manual override → Firefox → Chrome → Edge. Returns null per-source so the
/// caller can fall through; <see cref="GetSessionKey"/> throws only when every source fails.
/// </summary>
public sealed class BrowserCookieService(AppSettings settings)
{
	public string GetSessionKey()
	{
		if (!string.IsNullOrWhiteSpace(settings.ManualSessionKey))
			return settings.ManualSessionKey.Trim();

		var attempts = new List<string>();

		foreach (var (name, reader) in CookieReaders("sessionKey"))
		{
			try
			{
				var key = reader();
				if (!string.IsNullOrWhiteSpace(key))
					return key!;

				attempts.Add($"{name}: cookie not present");
			}
			catch (Exception ex)
			{
				attempts.Add($"{name}: {ex.Message}");
			}
		}

		throw new SessionKeyNotFoundException(
			"No claude.ai sessionKey found. Log in via Firefox, Chrome, or Edge, or set a manual key in Settings.\n"
			+ string.Join("\n", attempts));
	}

	/// <summary>
	/// Returns the org id from the <c>lastActiveOrg</c> cookie, or empty string when not found.
	/// Manual override (<see cref="AppSettings.OrgId"/>) takes precedence.
	/// </summary>
	public string GetOrgId()
	{
		if (!string.IsNullOrWhiteSpace(settings.OrgId))
			return settings.OrgId.Trim();

		foreach (var (_, reader) in CookieReaders("lastActiveOrg"))
		{
			try
			{
				var value = reader();
				if (!string.IsNullOrWhiteSpace(value))
					return value!;
			}
			catch
			{
				// fall through to next browser
			}
		}

		return "";
	}

	private IEnumerable<(string Name, Func<string?> Reader)> CookieReaders(string cookieName)
	{
		yield return ("Firefox", () => ReadFirefox(FirefoxUserDataDir, cookieName));
		yield return ("Chrome", () => ReadChromium(ChromeUserDataDir, cookieName));
		yield return ("Edge", () => ReadChromium(EdgeUserDataDir, cookieName));
	}

	/// <summary>
	/// Returns every claude.ai cookie from the first browser that holds a <c>sessionKey</c>. Sending the
	/// whole jar (not just sessionKey) is what gets past Cloudflare: the native request then carries the same
	/// <c>cf_clearance</c>/<c>__cf_bm</c> clearance the browser earned. A manual key yields a single-cookie jar.
	/// </summary>
	public CookieJar GetCookieJar()
	{
		if (!string.IsNullOrWhiteSpace(settings.ManualSessionKey))
			return new CookieJar("Manual",
				new Dictionary<string, string>(StringComparer.Ordinal) { ["sessionKey"] = settings.ManualSessionKey.Trim() });

		var attempts = new List<string>();
		foreach (var (name, reader) in AllCookieReaders())
		{
			try
			{
				var jar = reader();
				if (jar.TryGetValue("sessionKey", out var sk) && !string.IsNullOrWhiteSpace(sk))
					return new CookieJar(name, jar);

				attempts.Add($"{name}: sessionKey not present");
			}
			catch (Exception ex)
			{
				attempts.Add($"{name}: {ex.Message}");
			}
		}

		throw new SessionKeyNotFoundException(
			"No claude.ai sessionKey found. Log in via Firefox, Chrome, or Edge, or set a manual key in Settings.\n"
			+ string.Join("\n", attempts));
	}

	private IEnumerable<(string Name, Func<IReadOnlyDictionary<string, string>> Reader)> AllCookieReaders()
	{
		yield return ("Firefox", () => ReadFirefoxAll(FirefoxUserDataDir));
		yield return ("Chrome", () => ReadChromiumAll(ChromeUserDataDir));
		yield return ("Edge", () => ReadChromiumAll(EdgeUserDataDir));
	}

	// --- Firefox (plaintext sqlite) ---

	private string? ReadFirefox(string profilesPath, string cookieName)
	{
		if (!Directory.Exists(profilesPath))
			return null;

		// Multiple profiles can exist; pick the most-recently-written cookie DB (the active profile).
		var dbPath = Directory.GetDirectories(profilesPath)
			.Select(p => Path.Combine(p, "cookies.sqlite"))
			.Where(File.Exists)
			.OrderByDescending(File.GetLastWriteTimeUtc)
			.FirstOrDefault();
		if (dbPath is null)
			return null;

		return WithTempCopy(dbPath, temp =>
		{
			using var conn = new SqliteConnection($"Data Source={temp};Mode=ReadOnly");
			conn.Open();
			using var cmd = conn.CreateCommand();
			cmd.CommandText = $"SELECT value FROM moz_cookies WHERE host LIKE '%claude.ai%' AND name = '{cookieName}' LIMIT 1";
			return cmd.ExecuteScalar() as string;
		});
	}

	private IReadOnlyDictionary<string, string> ReadFirefoxAll(string profilesPath)
	{
		var jar = new Dictionary<string, string>(StringComparer.Ordinal);
		if (!Directory.Exists(profilesPath))
			return jar;

		var dbPath = Directory.GetDirectories(profilesPath)
			.Select(p => Path.Combine(p, "cookies.sqlite"))
			.Where(File.Exists)
			.OrderByDescending(File.GetLastWriteTimeUtc)
			.FirstOrDefault();
		if (dbPath is null)
			return jar;

		return WithTempCopy(dbPath, temp =>
		{
			var d = new Dictionary<string, string>(StringComparer.Ordinal);
			using var conn = new SqliteConnection($"Data Source={temp};Mode=ReadOnly");
			conn.Open();
			using var cmd = conn.CreateCommand();
			cmd.CommandText = "SELECT name, value FROM moz_cookies WHERE host LIKE '%claude.ai%'";
			using var r = cmd.ExecuteReader();
			while (r.Read())
				d[r.GetString(0)] = r.GetString(1);
			return (IReadOnlyDictionary<string, string>)d;
		});
	}

	public static string DefaultFirefoxUserData => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mozilla", "Firefox", "Profiles");

	// --- Chromium (Chrome / Edge): AES-GCM encrypted value + DPAPI-wrapped key ---

	public static string DefaultChromeUserData => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data");

	public static string DefaultEdgeUserData => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "User Data");

	private string FirefoxUserDataDir => string.IsNullOrWhiteSpace(settings.FirefoxProfilesPath)
		? DefaultFirefoxUserData : settings.FirefoxProfilesPath;

	private string ChromeUserDataDir => string.IsNullOrWhiteSpace(settings.ChromeUserDataPath)
		? DefaultChromeUserData : settings.ChromeUserDataPath;

	private string EdgeUserDataDir => string.IsNullOrWhiteSpace(settings.EdgeUserDataPath)
		? DefaultEdgeUserData : settings.EdgeUserDataPath;

	private static string? ReadChromium(string userDataDir, string cookieName)
	{
		if (!Directory.Exists(userDataDir))
			return null;

		var aesKey = LoadChromiumAesKey(userDataDir);
		if (aesKey is null)
			return null;

		// Cookies live per-profile (Default, Profile 1, …); scan all and take the newest claude.ai hit.
		var dbs = new List<string>();
		foreach (var profile in new[] { "Default" }.Concat(
			Directory.EnumerateDirectories(userDataDir, "Profile *").Select(Path.GetFileName)!))
		{
			var db = Path.Combine(userDataDir, profile!, "Network", "Cookies");
			if (File.Exists(db))
				dbs.Add(db);
		}

		foreach (var db in dbs.OrderByDescending(File.GetLastWriteTimeUtc))
		{
			var blob = WithTempCopy(db, temp =>
			{
				using var conn = new SqliteConnection($"Data Source={temp};Mode=ReadOnly");
				conn.Open();
				using var cmd = conn.CreateCommand();
				cmd.CommandText = $"SELECT encrypted_value FROM cookies WHERE host_key LIKE '%claude.ai%' AND name = '{cookieName}' LIMIT 1";
				return cmd.ExecuteScalar() as byte[];
			});
			if (blob is { Length: > 0 } && DecryptChromiumValue(blob, aesKey) is { } value && value.Length > 0)
				return value;
		}
		return null;
	}

	private static IReadOnlyDictionary<string, string> ReadChromiumAll(string userDataDir)
	{
		var empty = (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal);
		if (!Directory.Exists(userDataDir))
			return empty;

		var aesKey = LoadChromiumAesKey(userDataDir);
		if (aesKey is null)
			return empty;

		var dbs = new List<string>();
		foreach (var profile in new[] { "Default" }.Concat(
			Directory.EnumerateDirectories(userDataDir, "Profile *").Select(Path.GetFileName)!))
		{
			var db = Path.Combine(userDataDir, profile!, "Network", "Cookies");
			if (File.Exists(db))
				dbs.Add(db);
		}

		// Prefer the newest profile DB that actually carries sessionKey; keep the first non-empty jar as fallback.
		IReadOnlyDictionary<string, string>? fallback = null;
		foreach (var db in dbs.OrderByDescending(File.GetLastWriteTimeUtc))
		{
			var jar = WithTempCopy(db, temp =>
			{
				var d = new Dictionary<string, string>(StringComparer.Ordinal);
				using var conn = new SqliteConnection($"Data Source={temp};Mode=ReadOnly");
				conn.Open();
				using var cmd = conn.CreateCommand();
				cmd.CommandText = "SELECT name, encrypted_value FROM cookies WHERE host_key LIKE '%claude.ai%'";
				using var r = cmd.ExecuteReader();
				while (r.Read())
				{
					var name = r.GetString(0);
					if (r.GetValue(1) is byte[] { Length: > 0 } blob
						&& DecryptChromiumValue(blob, aesKey) is { Length: > 0 } v)
						d[name] = v;
				}
				return d;
			});

			if (jar.ContainsKey("sessionKey"))
				return jar;
			if (fallback is null && jar.Count > 0)
				fallback = jar;
		}
		return fallback ?? empty;
	}

	private static byte[]? LoadChromiumAesKey(string userDataDir)
	{
		var localState = Path.Combine(userDataDir, "Local State");
		if (!File.Exists(localState))
			return null;

		using var doc = JsonDocument.Parse(File.ReadAllText(localState));
		if (!doc.RootElement.TryGetProperty("os_crypt", out var osCrypt)
			|| !osCrypt.TryGetProperty("encrypted_key", out var ek)
			|| ek.GetString() is not { } b64)
			return null;

		var encryptedKey = Convert.FromBase64String(b64);
		// Strip the "DPAPI" prefix, then unprotect under the current user.
		const string prefix = "DPAPI";
		if (encryptedKey.Length < prefix.Length || Encoding.ASCII.GetString(encryptedKey, 0, prefix.Length) != prefix)
			return null;
		var dpapiBlob = encryptedKey[prefix.Length..];
		return ProtectedData.Unprotect(dpapiBlob, optionalEntropy: null, DataProtectionScope.CurrentUser);
	}

	private static string? DecryptChromiumValue(byte[] blob, byte[] aesKey)
	{
		// v10/v11/v20 layout: [3-byte version prefix][12-byte nonce][ciphertext][16-byte GCM tag].
		// App-bound v20 (recent Chrome) needs a key we can't unwrap with DPAPI alone — skip gracefully.
		if (blob.Length < 3 + 12 + 16)
			return TryDpapiCookie(blob);
		var version = Encoding.ASCII.GetString(blob, 0, 3);
		if (version is not ("v10" or "v11" or "v20"))
			return TryDpapiCookie(blob);

		const int nonceLen = 12, tagLen = 16;
		var nonce = blob[3..(3 + nonceLen)];
		var tag = blob[^tagLen..];
		var cipher = blob[(3 + nonceLen)..^tagLen];
		var plain = new byte[cipher.Length];
		try
		{
			using var gcm = new AesGcm(aesKey, tagLen);
			gcm.Decrypt(nonce, cipher, tag, plain);
		}
		catch (CryptographicException)
		{
			// v20 app-bound entries fail here; fall through to manual entry.
			return null;
		}
		// v20 prepends a 32-byte metadata header to the plaintext.
		if (version == "v20" && plain.Length > 32)
			plain = plain[32..];
		return Encoding.UTF8.GetString(plain);
	}

	// Legacy Chromium cookies (pre-v10) were raw DPAPI blobs with no prefix.
	private static string? TryDpapiCookie(byte[] blob)
	{
		try
		{
			var plain = ProtectedData.Unprotect(blob, optionalEntropy: null, DataProtectionScope.CurrentUser);
			return Encoding.UTF8.GetString(plain);
		}
		catch (CryptographicException)
		{
			return null;
		}
	}

	// Cookie DBs are locked while the browser runs — copy to temp before reading.
	private static T WithTempCopy<T>(string dbPath, Func<string, T> read)
	{
		var temp = Path.Combine(Path.GetTempPath(), $"sleepprompt_cookies_{Guid.NewGuid():N}.sqlite");
		File.Copy(dbPath, temp, overwrite: true);
		try
		{
			return read(temp);
		}
		finally
		{
			try
			{
				File.Delete(temp);
			}
			catch { /* best effort */ }
		}
	}
}
