using usage;
using Xunit;

namespace usage.Tests;

public class UsageLogicTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Pace_is_fast_when_usage_leads_the_period()
    {
        var snap = new UsageSnapshot
        {
            UsedPercent = 80,
            PeriodStart = Now.AddHours(-10),
            PeriodEnd = Now.AddHours(10)
        };

        Assert.Equal("消耗偏快，比进度超前 30%", snap.DescribePace(Now));
    }

    [Fact]
    public void Pace_is_slow_when_usage_trails_the_period()
    {
        var snap = new UsageSnapshot
        {
            UsedPercent = 10,
            PeriodStart = Now.AddHours(-10),
            PeriodEnd = Now.AddHours(10)
        };

        Assert.Equal("消耗偏慢，比进度落后 40%", snap.DescribePace(Now));
    }

    [Fact]
    public void Pace_is_normal_at_the_threshold()
    {
        var snap = new UsageSnapshot
        {
            UsedPercent = 62,
            PeriodStart = Now.AddHours(-10),
            PeriodEnd = Now.AddHours(10)
        };

        Assert.Equal("节奏正常", snap.DescribePace(Now));
    }

    [Fact]
    public void Pace_reports_exhausted_and_unknown()
    {
        var exhausted = new UsageSnapshot
        {
            UsedPercent = 100,
            PeriodStart = Now.AddHours(-10),
            PeriodEnd = Now.AddHours(10)
        };
        var unknown = new UsageSnapshot { UsedPercent = 40 };

        Assert.Equal("额度已用尽", exhausted.DescribePace(Now));
        Assert.Equal("节奏未知", unknown.DescribePace(Now));
    }

    [Fact]
    public void Runout_uses_the_average_rate()
    {
        var snap = new UsageSnapshot
        {
            UsedPercent = 50,
            PeriodStart = Now.AddHours(-10),
            PeriodEnd = Now.AddDays(7)
        };

        Assert.Equal("按当前速度，约 10 小时 0 分 后用尽", snap.DescribeRunout(Now));
    }

    [Fact]
    public void Runout_stays_inside_the_period_when_the_rate_is_low()
    {
        var snap = new UsageSnapshot
        {
            UsedPercent = 10,
            PeriodStart = Now.AddHours(-10),
            PeriodEnd = Now.AddHours(10)
        };

        Assert.Equal("按当前速度，本周期内不会用完", snap.DescribeRunout(Now));
    }

    [Fact]
    public void Runout_waits_for_an_hour_of_usage()
    {
        var snap = new UsageSnapshot
        {
            UsedPercent = 20,
            PeriodStart = Now.AddMinutes(-30),
            PeriodEnd = Now.AddDays(6)
        };

        Assert.Null(snap.DescribeRunout(Now));
    }

    [Theory]
    [InlineData(null, "—")]
    [InlineData(-1, "已结束")]
    [InlineData(2 * 24 + 3, "2 天 3 小时")]
    [InlineData(2, "2 小时 5 分")]
    [InlineData(0, "3 分 4 秒")]
    public void FormatRemaining_covers_each_span(int? kind, string expected)
    {
        TimeSpan? span = kind switch
        {
            null => null,
            -1 => TimeSpan.FromSeconds(-5),
            2 * 24 + 3 => TimeSpan.FromHours(2 * 24 + 3),
            2 => TimeSpan.FromHours(2) + TimeSpan.FromMinutes(5),
            _ => TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(4)
        };

        Assert.Equal(expected, UsageSnapshot.FormatRemaining(span));
    }

    [Fact]
    public void PeriodLabel_recognizes_weekly_and_monthly()
    {
        var start = Now;
        Assert.Equal("每周", BillingClient.PeriodLabel("WEEKLY", null, null));
        Assert.Equal("每月", BillingClient.PeriodLabel("monthly", null, null));
        Assert.Equal("每周", BillingClient.PeriodLabel(null, start, start.AddDays(7)));
        Assert.Equal("每月", BillingClient.PeriodLabel(null, start, start.AddDays(30)));
        Assert.Equal("周期", BillingClient.PeriodLabel(null, start, start.AddDays(2)));
    }

    [Fact]
    public void Percent_is_clamped_to_the_display_range()
    {
        Assert.Equal(100, new UsageSnapshot { UsedPercent = 180 }.UsedPercent);
        Assert.Equal(0, new UsageSnapshot { UsedPercent = -3 }.UsedPercent);
        Assert.Equal(0, new UsageSnapshot { UsedPercent = double.NaN }.UsedPercent);
        Assert.Equal(40, new ProductShare { Percent = 40 }.Percent);
        Assert.Equal(0, new ProductShare { Percent = double.PositiveInfinity }.Percent);
    }

    [Theory]
    [InlineData(false, 3, 15)]
    [InlineData(true, 1, 1)]
    [InlineData(true, 2, 2)]
    [InlineData(true, 3, 5)]
    [InlineData(true, 4, 15)]
    public void Next_refresh_backs_off_after_failures(bool failed, int streak, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), MainWindow.NextRefreshDelay(failed, streak));
    }

    [Fact]
    public void Tray_icon_can_be_built_for_idle_and_full()
    {
        TrayService.EnsureIcon("—", darkGlyph: true);
        TrayService.EnsureIcon("100", darkGlyph: false);
    }
}

public class AuthLogicTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-06-01T00:00:00Z");

    [Fact]
    public void ParseAuthJson_prefers_the_xai_account()
    {
        const string json = """
            {
              "https://accounts.google.com": { "key": "old", "email": "old@x.com" },
              "https://auth.x.ai": {
                "key": "new",
                "email": "new@x.com",
                "refresh_token": "r",
                "user_id": "u",
                "first_name": "三",
                "last_name": "张",
                "expires_at": "2026-12-31T00:00:00Z"
              }
            }
            """;

        var auth = AuthService.ParseAuthJson(json);

        Assert.NotNull(auth);
        Assert.Equal("new", auth!.AccessToken);
        Assert.Equal("new@x.com", auth.Email);
        Assert.Equal("r", auth.RefreshToken);
        Assert.Equal("u", auth.UserId);
        Assert.Equal("张 三", auth.DisplayName);
        Assert.Equal(GrokAuth.DefaultClientId, auth.ClientId);
    }

    [Fact]
    public void ParseAuthJson_skips_entries_without_a_key()
    {
        const string json = """
            {
              "skip": { "email": "nope" },
              "other": { "key": "abc", "oidc_client_id": "client-1" }
            }
            """;

        var auth = AuthService.ParseAuthJson(json);

        Assert.NotNull(auth);
        Assert.Equal("abc", auth!.AccessToken);
        Assert.Equal("client-1", auth.ClientId);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{ "empty": { "email": "x" } }""")]
    public void ParseAuthJson_returns_null_when_nothing_is_usable(string json)
    {
        Assert.Null(AuthService.ParseAuthJson(json));
    }

    [Fact]
    public void ChooseAuth_prefers_a_fresh_memory_token_over_a_stale_file()
    {
        var memory = Token("mem", 60);
        var disk = Token("disk", 1);

        var chosen = AuthService.ChooseAuth(disk, Now.UtcDateTime, memory, Now.UtcDateTime, Now);

        Assert.Same(memory, chosen);
    }

    [Fact]
    public void ChooseAuth_prefers_the_later_expiry_when_both_are_fresh()
    {
        var memory = Token("mem", 30);
        var disk = Token("disk", 120);

        var chosen = AuthService.ChooseAuth(disk, Now.UtcDateTime, memory, Now.UtcDateTime, Now);

        Assert.Same(disk, chosen);
    }

    [Fact]
    public void ChooseAuth_uses_the_memory_refresh_token_when_it_is_newer()
    {
        var memory = Token("mem", -1);
        var disk = Token("disk", -1);

        var chosen = AuthService.ChooseAuth(
            disk,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            memory,
            new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            Now);

        Assert.Same(memory, chosen);
    }

    [Fact]
    public void ChooseAuth_uses_the_file_when_grok_rewrote_it_later()
    {
        var memory = Token("mem", -1);
        var disk = Token("disk", -1);

        var chosen = AuthService.ChooseAuth(
            disk,
            new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            memory,
            new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            Now);

        Assert.Same(disk, chosen);
    }

    [Fact]
    public void ChooseAuth_ignores_a_newer_memory_token_without_a_refresh_token()
    {
        var memory = new GrokAuth { AccessToken = "mem", ExpiresAt = Now.AddMinutes(-1) };
        var disk = Token("disk", -1);

        var chosen = AuthService.ChooseAuth(
            disk,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            memory,
            new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            Now);

        Assert.Same(disk, chosen);
    }

    [Fact]
    public void ChooseAuth_returns_null_when_both_sides_are_missing()
    {
        Assert.Null(AuthService.ChooseAuth(null, DateTime.MinValue, null, DateTime.MinValue, Now));
    }

    private static GrokAuth Token(string name, int minutes) => new()
    {
        AccessToken = name,
        RefreshToken = name + "-rt",
        ExpiresAt = Now.AddMinutes(minutes)
    };
}
