using Waddamburo.Game.Dan;
using Waddamburo.Skins.Nijiiro.Interpreter;
using Waddamburo.Skins.Nijiiro.Lua;
using Waddamburo.Game.Scenes;
using Waddamburo.Skins.Nijiiro;

namespace Waddamburo.App.Tests;

public sealed class NijiiroDanTests
{
    [Fact]
    public void DanResultUsesSongDeltasAndSeparateGaugeAndExamRows()
    {
        var globals = new LuaTable { ["Cabinet"] = new LuaTable() };
        var song = new DanCourseSong("demo", 3, "Example", 100, []);
        DanCourse course = new(7, "五級", "", [new("soul_gauge", [90], [95]), new("bads", [20], [15]),
            new("goods", [70, 80, 90], [80, 90, 100])], [song, song, song]);
        DanProgress first = new(40, 72, 20, 8, 40, 15, 123000);
        DanProgress total = new(60, 120, 35, 21, 45, 50, 222000);
        NijiiroLuaScreen.InstallDanResult(globals, new(course, [new(0, 3, 5, default) { MaxCombo = 40 }, new(0, 3, 6, default) { MaxCombo = 25 }], 2, total, 0) { SongEnds = [first] }, null);

        Assert.Equal("90 or more", NijiiroLuaScreen.DanTarget(course, "requirement_soul_gauge", null));
        Assert.Equal("Less than 20", NijiiroLuaScreen.DanTarget(course, "requirement_less_than_1_1", null));
        Assert.Equal("80以上", NijiiroLuaScreen.DanTarget(course, "requirement_or_higher_2_2",
            new Dictionary<string, string> { ["requirement_or_higher_pre"] = "%s以上" }));
        Assert.Equal("demo", globals["g_songTitle_"].Table![1].String);
        Assert.Equal(25, globals["g_maxComboNum_"].Table![2].Number);
        Assert.Equal(99000, globals["g_totalScore_"].Table![2].Number);
        Assert.Equal(0, globals["g_totalScore_"].Table![3].Number);
        Assert.True(globals["g_unreach_"].Table![3].IsTruthy);
        Assert.Equal(45, globals["g_gaugeBorder_"].Number);
        Assert.Equal(4, globals["g_odaiClearType_"].Table![1].Number);
        Assert.Equal(21, globals["g_odaiNum_"].Table![1].Table![1].Number);
        Assert.Equal(48, globals["g_odaiNum_"].Table![2].Table![2].Number);
        Assert.Equal(0, globals["g_odaiClearType_"].Table![3].Number);
    }

    [Theory]
    [InlineData(98, 49)]
    [InlineData(99, 49)] // the bar has no border_49.5: its line stood at the left end
    public void TheGaugeLineIsAWholeStep(int target, int line)
    {
        var globals = new LuaTable { ["Cabinet"] = new LuaTable() };
        var song = new DanCourseSong("demo", 3, "Example", 100, []);
        DanCourse course = new(7, "初段", "", [new("soul_gauge", [target], [100])], [song, song, song]);
        NijiiroLuaScreen.InstallDanResult(globals, new(course, [], 3, default, 1), null);
        Assert.Equal(line, globals["g_gaugeBorder_"].Number);
    }

    [Theory]
    [InlineData(3, 0, true)] // the plate shows a dan: a pass moves it up
    [InlineData(3, null, false)] // not kept (a guest's, an autoplay's)
    [InlineData(-6, 0, false)] // no dan on the plate
    public void APassMovesThePlatesDanUp(int worn, int? before, bool moves)
    {
        var globals = new LuaTable { ["Cabinet"] = new LuaTable() };
        var song = new DanCourseSong("demo", 3, "Example", 100, []);
        DanCourse course = new(7, "初段", "", [new("soul_gauge", [90], [95])], [song, song, song]);
        NijiiroLuaScreen.InstallDanResult(globals, new(course, [], 3, default, 1), before, worn);
        Assert.Equal(moves, globals["g_dispDani_"].IsTruthy);
        Assert.Equal(6, globals["g_odaiDani_"].Number);
        Assert.Equal(Math.Max(worn, 0), globals["g_playerDani_"].Number);
    }

    [Fact]
    public void EveryRankHasItsOwnBoardAndTheOthersShareTheLast()
    {
        static DanCourseStatus board(string name)
        {
            var song = new DanCourseSong("demo", 1, "Example", 10, []);
            var missing = new DanSongStatus(song, DanSongState.Missing, null);
            return new(new(1, name, name, [], [song, song, song]), [missing, missing, missing]);
        }

        var boards = NijiiroLuaScreen.DanBoards([board("六級"), board("達人"), board("五級"), board("Bonus"), board("五級")]);
        Assert.Equal((22, "五級", "達人"), (boards.Length, boards[0]?.Course.Name, boards[18]?.Course.Name));
        Assert.All(boards[1..18], Assert.Null);
        Assert.Equal(["六級", "Bonus", "五級"], boards[19..].Select(b => b?.Course.Name));
        Assert.Equal([null, "四級"], NijiiroLuaScreen.DanBoards([board("四級")]).Select(b => b?.Course.Name));
    }

    [Fact]
    public void DanScriptReadsOneBasedSongsAndExamTypes()
    {
        var lua = new LuaState();
        var cabinet = new LuaTable();
        lua.Globals["Cabinet"] = cabinet;
        var records = new LuaTable();
        var song = new DanCourseSong("demo", 2, "Example", 10, []);
        var track = new DanSongStatus(song, DanSongState.Missing, null);
        DanCourse course = new(7, "Example", "hash", [new("soul_gauge", [90], [95]), new("bads", [3, 2, 1], [1, 1, 1])],
            [song, song, song]);
        NijiiroLuaScreen.InstallDan(lua.Globals, records, [new(course, [track, track, track])],
            new(new Dictionary<string, string>(), [new(123, "demo", 0, [1, 2, 3])]),
            new Dictionary<string, int> { ["hash"] = 4 });
        var board = lua.Call(cabinet["DaniInfo"], 1)[0].Table!;
        Assert.Equal(5, records["normal_rank"].Table![1].Number); // the gold stamp
        Assert.Equal(123, board["songs"].Table![3].Table!["uid"].Number);
        Assert.Equal(3, board["songs"].Table![1].Table!["course"].Number); // hard, counted from 1
        var exam = board["borders"].Table![2].Table!;
        Assert.Equal(lua.Globals["NormaType"].Table!["kBadNum"], exam["cond_type"]);
        Assert.False(exam["is_gothrough"].IsTruthy);
    }

    [Fact]
    public void DojoKeepsTheAuthoredLayerOrderAndExamOrigin()
    {
        var scene = NijiiroGameplayScene.Create(new("dojo"), new Dictionary<int, (string, float, float)>
        {
            [33] = ("sky", 0, 0), [34] = ("backdrop", 0, 0), [36] = ("panel", 600, 450),
            [35] = ("rank", 0, 0), [10] = ("lane", 0, 240), [37] = ("gauge", 0, 0),
            [38] = ("card", 0, 240),
        });
        Assert.Equal(["donbg", "bg_nomal", "dani_enso", "dan_rank", "lane", "gage_don_1p_dani", "between"],
            scene.Layers.Take(7).Select(layer => layer.MovieId));
        Assert.Equal(400f, scene.Layers[2].Transform.X);
        Assert.Equal(300f, scene.Layers[2].Transform.Y);
        Assert.All(scene.Layers.Take(7), layer => Assert.NotNull(GameplaySceneComposition.Depth(layer.MovieId)));
    }
}
