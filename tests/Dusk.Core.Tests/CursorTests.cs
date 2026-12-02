using Dusk.Core;
using Xunit;

namespace Dusk.Core.Tests;

public sealed class CursorTests
{
    [Fact]
    public void SchemeParsingKeepsAllCursorRoles()
    {
        var value = string.Join(',',
            "C:\\Windows\\Cursors\\aero_arrow.cur",
            "C:\\Windows\\Cursors\\aero_helpsel.cur",
            "C:\\Windows\\Cursors\\aero_working.ani",
            "C:\\Windows\\Cursors\\aero_busy.ani",
            "",
            "",
            "C:\\Windows\\Cursors\\aero_pen.cur",
            "C:\\Windows\\Cursors\\aero_unavail.cur",
            "C:\\Windows\\Cursors\\aero_ns.cur",
            "C:\\Windows\\Cursors\\aero_ew.cur",
            "C:\\Windows\\Cursors\\aero_nwse.cur",
            "C:\\Windows\\Cursors\\aero_nesw.cur",
            "C:\\Windows\\Cursors\\aero_move.cur",
            "C:\\Windows\\Cursors\\aero_up.cur",
            "C:\\Windows\\Cursors\\aero_link.cur",
            "C:\\Windows\\Cursors\\aero_pin.cur",
            "C:\\Windows\\Cursors\\aero_person.cur",
            "@C:\\Windows\\System32\\main.cpl,-1020");

        var scheme = Cursors.ParseScheme("Windows Aero", value);

        Assert.NotNull(scheme);
        Assert.Equal("Windows Aero", scheme.Name);
        Assert.Equal("C:\\Windows\\Cursors\\aero_arrow.cur", scheme.ArrowPath);
        Assert.Equal(17, scheme.Paths.Count);
        Assert.Equal("C:\\Windows\\Cursors\\aero_person.cur", scheme.Paths[16]);
        Assert.Equal("", scheme.Paths[4]);
    }

    [Fact]
    public void SchemeWithoutAnyCursorPathsIsIgnored()
    {
        Assert.Null(Cursors.ParseScheme("Empty", ",,,,,"));
        Assert.Null(Cursors.ParseScheme("Empty", ""));
    }

    [Fact]
    public void CursorSizeMapsToWindowsBaseSizes()
    {
        Assert.Equal(32, Cursors.BaseSizeFor(1));
        Assert.Equal(96, Cursors.BaseSizeFor(5));
        Assert.Equal(256, Cursors.BaseSizeFor(15));
        Assert.Equal(32, Cursors.BaseSizeFor(0));
        Assert.Equal(256, Cursors.BaseSizeFor(99));
    }

    [Fact]
    public void InvalidCursorSettingsFallBackToSafeDefaults()
    {
        var settings = new Settings
        {
            LightCursorStyle = (CursorStyle)99,
            DarkCursorStyle = (CursorStyle)2,
            CursorSize = 99
        };

        var safe = settings.Sanitized();

        Assert.Equal(CursorStyle.White, safe.LightCursorStyle);
        Assert.Equal(CursorStyle.White, safe.DarkCursorStyle);
        Assert.Equal(15, safe.CursorSize);
        Assert.False(safe.AutoApplyCursor);
    }
}
