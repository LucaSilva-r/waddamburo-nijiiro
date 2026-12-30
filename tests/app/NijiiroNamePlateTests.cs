using Waddamburo.Formats.Lmb;
using Waddamburo.Formats.Package;
using Waddamburo.Lumen.Runtime;
using Waddamburo.Skins.Nijiiro;

namespace Waddamburo.App.Tests;

public sealed class NijiiroNamePlateTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 1, 1)]
    [InlineData(0, 2, 2)]
    [InlineData(1, 3, 3)]
    [InlineData(0, 999, 0)]
    public void TitleAndPlayerStayOnTheirSelectedFrames(int side, int plate, int expected)
    {
        const string movie = """
            {
              "format": 1, "root": "root",
              "texts": { "label": { "rect": [0,0,100,30], "size": 20, "text": "" } },
              "sprites": {
                "background": { "frames": 4, "labels": {"wood":0,"rainbow":1,"gold":2,"purple":3}, "layers":[] },
                "clears": { "frames": 3, "labels": {"5kyuu_red":0,"5kyuu_gold":1,"14dan_gold":2}, "layers":[] },
                "badge": { "frames": 2, "labels": {"clear":0,"full":1},
                  "layers": [ {"character":"clears","name":"dani_clear_instance","keys":[{"frame":0}]} ] },
                "board": { "frames": 6, "labels": {"1p_coin":0,"2p_coin":1,"1p_shougou":2,"2p_shougou":3,"1p_dani":4,"1p_shougou_dani":5},
                  "layers": [
                    {"character":"badge","name":"dani","keys":[{"frame":0}]},
                    {"character":"background","name":"title_instance","keys":[{"frame":0}]},
                    {"character":"label","name":"text_name","keys":[{"frame":0}]},
                    {"character":"label","name":"text_title","keys":[{"frame":0}]}
                  ] },
                "root": { "frames":1, "layers":[{"character":"board","name":"main","keys":[{"frame":0}]}] }
              }
            }
            """;
        var definition = LmbSemanticReader.Read(LmbFile.Parse(MoviePackage.Assemble(movie, _ => "").Lmb),
            validationContext: new LmbSemanticValidationContext(0));
        var player = new LumenPlayer(definition.Value, 1280, 720);
        player.Advance(LumenInputSnapshot.Empty);
        NijiiroGameplaySkin.SetNamePlate(player, side, "Sample", "Champion", plate, null);
        for (var frame = 0; frame < 17; frame++) player.Advance(LumenInputSnapshot.Empty);
        Assert.Equal((side + 2, false), player.InstanceFrame("main"));
        Assert.Equal((expected, false), player.InstanceFrame("main/title_instance"));
        var labels = player.CreateRenderSnapshot().Quads.Select(q => q.NativeSurface?.Value).ToArray();
        Assert.Contains(labels, key => key?.EndsWith(":Sample", StringComparison.Ordinal) == true);
        Assert.Contains(labels, key => key?.EndsWith(":Champion", StringComparison.Ordinal) == true);
        NijiiroGameplaySkin.SetNamePlate(player, side, "Guest", "", 0, null);
        Assert.Equal((side, false), player.InstanceFrame("main"));
        Assert.False(player.IsInstanceVisible("main/title_instance"));
        foreach (var (rank, gold, frame) in new[] { (7, false, 0), (7, true, 1), (25, true, 2) })
        {
            NijiiroGameplaySkin.SetNamePlate(player, 0, "Sample", "", 0,
                NijiiroGameplaySkin.DanLabel(new(1, "a") { DanRank = rank, DanGold = gold }));
            Assert.Equal((4, false), player.InstanceFrame("main"));
            Assert.Equal((frame, false), player.InstanceFrame("main/dani/dani_clear_instance"));
        }
        // Ranks below 5th kyu have no badge of Nijiiro's.
        Assert.Null(NijiiroGameplaySkin.DanLabel(new(1, "a") { DanRank = 6 }));
    }
}
