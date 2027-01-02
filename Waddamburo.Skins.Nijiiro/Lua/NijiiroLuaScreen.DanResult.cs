using Waddamburo.Game.Dan;
using Waddamburo.Skins.Nijiiro.Interpreter;

namespace Waddamburo.Skins.Nijiiro.Lua;

public sealed partial class NijiiroLuaScreen
{
    // The movie requests the current course's thresholds as dynamic word-list keys.
    internal static string? DanTarget(DanCourse course, string key, IReadOnlyDictionary<string, string>? words)
    {
        if (key == "requirement_soul_gauge")
            return course.Requirements.Find(e => e.Type == "soul_gauge") is { Red.Length: > 0 } gauge
                ? Requirement(words, "", gauge.Red[0]) : ""; // under the bar's line, without the percent sign
        if (key.Split('_') is not ["requirement", _, _, var row, var song]
            || !int.TryParse(row, out var index) || index is < 1 or > 3
            || !int.TryParse(song, out var column) || column is < 1 or > 3
            || course.Requirements.Where(e => e.Type != "soul_gauge").ElementAtOrDefault(index - 1) is not { Red.Length: > 0 } exam)
            return null;
        return Requirement(words, exam.Type, DanExams.Target(exam.Red, column - 1));
    }

    // before: the player's best pass of the course until this one was kept; null: it was not (a guest's, an autoplay's).
    // worn: the dan on the player's name plate, as the game numbers it (0 or less: none shown).
    internal static void InstallDanResult(LuaTable g, DanCourseResult result, int? before, int worn = 0, bool rightDrum = false)
    {
        var course = result.Course;
        var rank = course.Rank is >= 6 and <= 24 ? course.Rank - 5 : Extra;
        g["Cabinet"].Table!["DaniInfo"] = fn("DaniInfo", c => c.Return(table(("is_hiddens", list(false, false, false)))));
        g["g_joinSide_"] = rightDrum ? 2 : 1;
        g["g_odaiDani_"] = rank;
        // A first pass moves the plate's badge up to this course. ponytail: the badge the site gives may be another
        // series'; it is back on the next screen.
        g["g_dispDani_"] = worn > 0 && rank != Extra && before is not null;
        g["g_playerDani_"] = Math.Max(0, worn);
        g["g_isGaiden_"] = false;
        g["g_arrivalSongCnt_"] = result.SongsPlayed;
        g["g_consistentMaxComboNum_"] = result.Total.MaxCombo;
        g["g_tamashiiGaugeValue_"] = result.Total.GaugePercent;
        g["g_tamashiiGauge_"] = result.Total.GaugePercent / 2;
        var gauge = course.Requirements.Find(e => e.Type == "soul_gauge");
        g["g_gaugeBorderValue_"] = gauge?.Red.FirstOrDefault() ?? 0;
        g["g_gaugeBorder_"] = Math.Floor(g["g_gaugeBorderValue_"].Number / 2); // a label of the bar: border_0 to border_50
        g["g_gaugeGoodBorder_"] = gauge?.Gold.FirstOrDefault() ?? 0;
        g["g_odaiResult_"] = result.Pass;
        foreach (var name in new[] { "getRewardNum", "noticeRewardNum", "optionSpeed", "optionRandomlv", "optionNoteDrawAdjust" })
            g[$"g_{name}_"] = 0;
        // Any option but none has the screen say that the challenge is not recorded; this one shows nowhere else.
        g["g_optionNeiro_"] = before is null && result.Pass > 0 ? 1 : 0;
        g["g_optionReverse_"] = g["g_optionDron_"] = false;
        // The other ranks count as tried: a first pass of all gives a song folder on the cabinet's Song Select, which ours lacks.
        g["g_daniRank_"] = new LuaTable { MissingIndex = (_, index) => index.Number == rank ? clearRank(before ?? 0) : 1 };

        // Song ends are cumulative. The last song can end early when an exam fails.
        DanProgress end(int i) => i < 0 ? default : i >= result.SongsPlayed - 1 ? result.Total : result.SongEnds.ElementAtOrDefault(i);
        LuaTable rows(Func<int, LuaValue> value) => list(value(0), value(1), value(2));
        DanSongResult song(int i) => result.Songs.ElementAtOrDefault(i);
        g["g_songTitle_"] = rows(i => course.Songs.ElementAtOrDefault(i)?.SongKey ?? "");
        g["g_difficulty_"] = rows(i => song(i).Course);
        g["g_diffRank_"] = rows(i => song(i).Level);
        g["g_goodNum_"] = rows(i => song(i).Counts.Goods);
        g["g_okNum_"] = rows(i => song(i).Counts.Oks);
        g["g_badNum_"] = rows(i => song(i).Counts.Bads);
        g["g_dramrollNum_"] = rows(i => song(i).Counts.Rolls);
        g["g_totalScore_"] = rows(i => end(i).Score - end(i - 1).Score);
        g["g_maxComboNum_"] = rows(i => song(i).MaxCombo);
        g["g_HiScore_"] = list(0, 0, 0);
        g["g_isHidden_"] = list(false, false, false);
        g["g_unreach_"] = rows(i => i >= result.SongsPlayed);

        // Results have a dedicated gauge and three exam rows. Their type IDs differ from selection.
        var exams = course.Requirements.Where(e => e.Type != "soul_gauge").ToArray();
        DanRequirement? exam(int i) => exams.ElementAtOrDefault(i);
        g["g_odaiType_"] = rows(i => exam(i)?.Red.Length > 1 ? 3 : 0);
        g["g_odaiGaugeType_"] = rows(i => exam(i)?.Type is "bads" or "oks" ? 1 : 0);
        g["g_odaiBorder_"] = rows(i => rows(j => exam(i)?.Red.ElementAtOrDefault(j) ?? 0));
        g["g_odaiGoodBorder_"] = rows(i => rows(j => exam(i)?.Gold.ElementAtOrDefault(j) ?? 0));
        g["g_odaiNum_"] = rows(i => rows(j => exam(i) is not { } e ? 0 : e.Red.Length == 1
            ? j == 0 ? DanExams.ValueOf(e.Type, result.Total) : 0 : DanExams.ValueOf(e, end(j), end(j - 1))));
        g["g_odaiClearType_"] = rows(i => exam(i)?.Type switch
        {
            "goods" => 2, "oks" => 3, "bads" => 4, "combo" => 5, "rolls" => 6, "score" => 7, "hits" => 8, _ => 0,
        });
    }
}
