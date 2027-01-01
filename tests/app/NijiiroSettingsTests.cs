using Waddamburo.App.Flow.Cabinet;
using Waddamburo.App.Home;
using Waddamburo.Game.Flow;
using Page = Waddamburo.App.Home.SettingsPage;

namespace Waddamburo.App.Tests;

public sealed class NijiiroSettingsTests
{
    // The board's parts are movies of their own here: a layout moves them with the board, and the 4:3 screen each to its place.
    [Fact]
    public void LayoutsReachTheBoardsOwnMoviesAndTheTwoHalvesMirrorEachOther()
    {
        foreach (var role in new[] { "taiko", "combo_number", "lane_obi" })
            Assert.Equal("board", Waddamburo.Game.Gameplay.StageEffects.TargetOf(role));
        foreach (var element in new[] { "score", "course", "rollcounter", "combo", "board", "playfield", "nameplate", "don" })
        {
            var (upper, lower) = (Frontends.NijiiroModule.FourThree(element, true, false), Frontends.NijiiroModule.FourThree(element, true, true));
            Assert.Equal((upper.Height, upper.Scale, upper.X), (lower.Height, lower.Scale, lower.X));
            Assert.InRange(upper.Y + lower.Y, -1, 1);
        }
    }

    private static OverlayPage child(OverlayPage parent, Page page) =>
        Assert.Single(parent.Rows().Where(row => row.Opens != null).Select(row => row.Opens!()), p => Equals(p.Tag, page));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NijiiroHasItsOwnFrontendAndRespectsCabinetMode(bool home)
    {
        using var service = new ServiceMenu(null!, "", new Bookkeeping(null)) { SwitchMode = _ => { } };
        var settings = new ArcadeSettings { Frontend = FrontendKind.Nijiiro, Home = home, SkinFolder = "fixture" };
        Assert.Same(Frontends.NijiiroModule.Offers, Frontends.Frontend.For(settings));
        var root = service.Root(settings);
        var pages = root.Rows().Where(row => row.Opens != null).Select(row => row.Opens!().Tag).ToArray();
        Assert.DoesNotContain(Page.Skin, pages);
        Assert.Contains(Page.Visuals, pages);
        // Only what its screen has: no runners, no Waiwai; and no Green theme to pick.
        var visuals = child(root, Page.Visuals);
        var switches = new[] { Page.Stage, Page.Lane, Page.Hud }.SelectMany(page => child(visuals, page).Rows()).Where(row => row.Step != null).ToArray();
        Assert.Equal(ArcadeSettings.VisualOptions().Count() - 2, switches.Length);
        Assert.DoesNotContain(switches, row => row.Label == Strings.T("settings.green_show_runners") || row.Label == Strings.T("settings.green_show_cut_ins"));
        Assert.DoesNotContain(visuals.Rows(), row => row.Label == Strings.T("settings.gameplay_skin"));
        Assert.Equal(!home, pages.Contains(Page.Coin));
        // The corner buttons for the mouse, as on Green: at home only.
        Assert.Equal(home, child(root, Page.Drums).Rows().Any(row => row.Label == Strings.T("settings.green_mouse_buttons")));
        var system = child(root, Page.General);
        var row = Assert.Single(system.Rows(), r => r.Label == Strings.T("service.frontend"));
        Assert.Contains(Strings.T("service.frontend.nijiiro"), row.Value!());
        service.Menu.Open(system, home);
        row.Enter!();
        var choices = service.Menu.Page!.Rows();
        Assert.Contains(choices, r => r.Label == Strings.T("service.frontend.nijiiro") && !r.Selectable);
        Assert.Contains(choices, r => r.Label == Strings.T("service.frontend.waddamburo") && r.Selectable);
    }
}
