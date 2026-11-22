using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SymlinkManager.Models;

namespace SymlinkManager.Services;

/// <summary>
/// Single-account authentication. On first run there is no account: the web UI asks for one,
/// guarded by a one-time setup code printed to the server log. The account (PBKDF2 password
/// hash plus a random session-signing key) is stored in DATA_DIR/auth.json. Sessions are
/// stateless signed cookie tokens, so they survive restarts and die when the account is reset.
/// </summary>
public class AuthService
{
    public const int MinPasswordLength = 8;
    public static readonly TimeSpan SessionLife = TimeSpan.FromDays(14);
    private const int Iterations = 600_000;
    private const int MaxFailures = 5;
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(1);
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O/1/I

    private record Account(string Username, string Hash, string SessionKey);

    private readonly string _file;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _lock = new();
    private Account? _account;
    private string? _setupCode;
    private readonly Dictionary<string, (int Fails, DateTimeOffset Until)> _failures = new();

    public AuthService(string dataDir, Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        Directory.CreateDirectory(dataDir);
        _file = Path.Combine(Path.GetFullPath(dataDir), "auth.json");
        if (File.Exists(_file))
            _account = JsonSerializer.Deserialize<Account>(File.ReadAllText(_file), JsonSerializerOptions.Web)
                ?? throw new InvalidDataException("auth.json is empty or invalid.");
        else
            _setupCode = new string(Enumerable.Range(0, 8).Select(_ => CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)]).ToArray());
    }

    public bool SetupRequired { get { lock (_lock) return _account == null; } }

    /// <summary>The one-time setup code (XXXX-XXXX) while no account exists, otherwise null.</summary>
    public string? SetupCodeDisplay { get { lock (_lock) return _setupCode == null ? null : _setupCode[..4] + "-" + _setupCode[4..]; } }

    /// <summary>Creates the first account (needs the setup code) and returns a session token.</summary>
    public string Setup(string? username, string? password, string? code, string client)
    {
        CheckNotLocked(client);
        string? expected;
        lock (_lock) { if (_account != null) throw new ServiceException(409, "Setup has already been completed."); expected = _setupCode; }
        var given = new string((code ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (expected == null || !FixedEquals(given, expected))
        {
            RegisterFailure(client);
            throw new ServiceException(403, "Invalid setup code.");
        }
        var name = (username ?? "").Trim();
        if (name.Length is < 1 or > 64 || name.Any(char.IsControl))
            throw new ServiceException(400, "Username must be 1-64 characters.");
        if (password == null || password.Length < MinPasswordLength || password.Length > 256)
            throw new ServiceException(400, $"Password must be {MinPasswordLength}-256 characters.");

        var account = new Account(name, HashPassword(password), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        lock (_lock)
        {
            if (_account != null) throw new ServiceException(409, "Setup has already been completed.");
            Save(account);
            _account = account;
            _setupCode = null;
        }
        Succeeded(client);
        return CreateToken(account);
    }

    /// <summary>Checks credentials (rate limited per client) and returns a session token.</summary>
    public string Login(string? username, string? password, string client)
    {
        CheckNotLocked(client);
        Account? account;
        lock (_lock) account = _account;
        if (account == null) throw new ServiceException(409, "No account exists yet. Complete setup first.");
        var userOk = FixedEquals(username ?? "", account.Username);
        var passOk = password is { Length: <= 256 } && VerifyPassword(password, account.Hash); // always hash: no user-name timing hint
        if (!(userOk && passOk))
        {
            RegisterFailure(client);
            throw new ServiceException(401, "Incorrect username or password.");
        }
        Succeeded(client);
        return CreateToken(account);
    }

    /// <summary>The signed-in username for a session token, or null if missing, forged or expired.</summary>
    public string? TryGetUser(string? token)
    {
        Account? account;
        lock (_lock) account = _account;
        if (account == null || string.IsNullOrEmpty(token)) return null;
        var dot = token.IndexOf('.');
        if (dot <= 0 || !long.TryParse(token[..dot], out var expires)) return null;
        if (_now().ToUnixTimeSeconds() >= expires) return null;
        return FixedEquals(token[(dot + 1)..], Sign(account, expires)) ? account.Username : null;
    }

    // --- tokens
    private string CreateToken(Account a)
    {
        var expires = _now().Add(SessionLife).ToUnixTimeSeconds();
        return expires + "." + Sign(a, expires);
    }

    private static string Sign(Account a, long expires)
    {
        using var h = new HMACSHA256(Convert.FromBase64String(a.SessionKey));
        var mac = h.ComputeHash(Encoding.UTF8.GetBytes("v1|" + a.Username + "|" + expires));
        return Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    // --- password hashing (PBKDF2-SHA256, no extra packages)
    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out var iterations) || iterations < 1)
            return false;
        try
        {
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parts[2]), iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    // --- persistence
    private void Save(Account account)
    {
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(account, JsonSerializerOptions.Web));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, _file, overwrite: true);
    }

    // --- brute-force protection: MaxFailures bad attempts from one client lock it out for a minute
    private void CheckNotLocked(string client)
    {
        lock (_lock)
        {
            if (_failures.TryGetValue(client, out var f) && f.Until > _now())
                throw new ServiceException(429, $"Too many attempts. Try again in {Math.Ceiling((f.Until - _now()).TotalSeconds)} seconds.");
        }
    }

    private void RegisterFailure(string client)
    {
        lock (_lock)
        {
            if (_failures.Count > 1000)
                foreach (var k in _failures.Where(p => p.Value.Until <= _now()).Select(p => p.Key).ToList()) _failures.Remove(k);
            var fails = _failures.TryGetValue(client, out var f) ? f.Fails + 1 : 1;
            _failures[client] = fails >= MaxFailures ? (0, _now().Add(Lockout)) : (fails, DateTimeOffset.MinValue);
        }
    }

    private void Succeeded(string client) { lock (_lock) _failures.Remove(client); }
}
