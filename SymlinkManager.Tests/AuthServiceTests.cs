using SymlinkManager.Services;

namespace SymlinkManager.Tests;

public class AuthServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "slm10-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _clock = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public AuthServiceTests() { }
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private AuthService Make() => new(_dir, () => _clock);
    private static string Code(AuthService a) => a.SetupCodeDisplay!;

    [Fact]
    public void FirstRun_RequiresSetup_AndShowsFormattedCode()
    {
        var a = Make();
        Assert.True(a.SetupRequired);
        Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}$", Code(a));
    }

    [Fact]
    public void Setup_WithCode_CreatesAccount_ReturnsValidSession_AndClosesSetup()
    {
        var a = Make();
        var token = a.Setup("brent", "correct horse", Code(a).ToLowerInvariant().Replace("-", ""), "c1");
        Assert.False(a.SetupRequired);
        Assert.Null(a.SetupCodeDisplay);
        Assert.Equal("brent", a.TryGetUser(token));
        Assert.Equal(409, Assert.Throws<ServiceException>(() => a.Setup("x", "another-pass", "AAAA-AAAA", "c1")).Status);
    }

    [Fact]
    public void Setup_WithWrongCode_Is403_AndCreatesNothing()
    {
        var a = Make();
        Assert.Equal(403, Assert.Throws<ServiceException>(() => a.Setup("brent", "correct horse", "WRONG-000", "c1")).Status);
        Assert.True(a.SetupRequired);
    }

    [Fact]
    public void Setup_RejectsShortPasswordAndBlankUsername()
    {
        var a = Make();
        Assert.Equal(400, Assert.Throws<ServiceException>(() => a.Setup("brent", "short", Code(a), "c1")).Status);
        Assert.Equal(400, Assert.Throws<ServiceException>(() => a.Setup("  ", "long enough pw", Code(a), "c1")).Status);
        Assert.True(a.SetupRequired);
    }

    [Fact]
    public void Account_PersistsAcrossRestart_AndSessionsSurvive()
    {
        var a = Make();
        var token = a.Setup("brent", "correct horse", Code(a), "c1");
        var b = Make();
        Assert.False(b.SetupRequired);
        Assert.Null(b.SetupCodeDisplay);
        Assert.Equal("brent", b.TryGetUser(token));
        Assert.NotNull(b.Login("brent", "correct horse", "c1"));
    }

    [Fact]
    public void Login_RejectsBadCredentials_WithoutRevealingWhichIsWrong()
    {
        var a = Make();
        a.Setup("brent", "correct horse", Code(a), "c1");
        var e1 = Assert.Throws<ServiceException>(() => a.Login("brent", "wrong", "c2"));
        var e2 = Assert.Throws<ServiceException>(() => a.Login("nobody", "correct horse", "c2"));
        Assert.Equal(401, e1.Status);
        Assert.Equal(e1.Message, e2.Message);
    }

    [Fact]
    public void Login_BeforeSetup_Is409()
    {
        var a = Make();
        Assert.Equal(409, Assert.Throws<ServiceException>(() => a.Login("a", "b", "c1")).Status);
    }

    [Fact]
    public void Tokens_AreRejectedWhenTamperedForgedOrExpired()
    {
        var a = Make();
        var token = a.Setup("brent", "correct horse", Code(a), "c1");
        var dot = token.IndexOf('.');
        var later = long.Parse(token[..dot]) + 1000;
        Assert.Null(a.TryGetUser(later + token[dot..]));       // changed expiry, old signature
        Assert.Null(a.TryGetUser(token[..^2] + "xx"));          // changed signature
        Assert.Null(a.TryGetUser(""));
        Assert.Null(a.TryGetUser(null));
        Assert.Null(a.TryGetUser("garbage"));
        _clock = _clock.Add(AuthService.SessionLife).AddSeconds(1);
        Assert.Null(a.TryGetUser(token));                       // expired
    }

    [Fact]
    public void Tokens_FromAnotherInstallation_AreRejected()
    {
        var a = Make();
        var token = a.Setup("brent", "correct horse", Code(a), "c1");
        Directory.Delete(_dir, true);                           // account reset
        var b = Make();
        b.Setup("brent", "correct horse", Code(b), "c1");
        Assert.Null(b.TryGetUser(token));
    }

    [Fact]
    public void FiveFailures_LockTheClientOutForAMinute_ThenItRecovers()
    {
        var a = Make();
        a.Setup("brent", "correct horse", Code(a), "c1");
        for (int i = 0; i < 5; i++)
            Assert.Equal(401, Assert.Throws<ServiceException>(() => a.Login("brent", "nope", "evil")).Status);
        Assert.Equal(429, Assert.Throws<ServiceException>(() => a.Login("brent", "correct horse", "evil")).Status);
        Assert.NotNull(a.Login("brent", "correct horse", "other-client")); // other clients unaffected
        _clock = _clock.AddSeconds(61);
        Assert.NotNull(a.Login("brent", "correct horse", "evil"));
    }

    [Fact]
    public void PasswordHash_IsSaltedAndVerifies()
    {
        var h1 = AuthService.HashPassword("pw-pw-pw-pw");
        var h2 = AuthService.HashPassword("pw-pw-pw-pw");
        Assert.NotEqual(h1, h2);
        Assert.True(AuthService.VerifyPassword("pw-pw-pw-pw", h1));
        Assert.False(AuthService.VerifyPassword("other", h1));
        Assert.False(AuthService.VerifyPassword("pw-pw-pw-pw", "not a hash"));
    }
}
