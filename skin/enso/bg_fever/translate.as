// The stage behind the dancers (bg_fever_*.nulm), out from the clear line on.
_root._solidShapes = true; // some fade through a plain white or black sheet
(function() {
    var shown = false;
    Wd.on("play.gaugeCleared", function(cleared) {
        if ((cleared == true) == shown) return;
        shown = !shown;
        _root.gotoAndPlay(shown ? "normal_fever" : "fever_normal");
    });

    // The normal stages (bg_fever_a_*) scroll in clips that run unseen from the start of the song. They start over on
    // the label scroll_start, where the way in has brought its own pieces to their first picture.
    var SCROLL_START = 30;
    if (_root.fever_mc == undefined) return;
    _root.createEmptyMovieClip("translatorTimer", 99999).onEnterFrame = function() {
        if (_root._currentframe != SCROLL_START) return;
        var stage = _root.fever_mc;
        stage.gotoAndPlay(1);
        stage.scroll_left_mc.gotoAndPlay(1);
        stage.scroll_left2_mc.gotoAndPlay(1);
        stage.scroll_left3_mc.gotoAndPlay(1);
    };
})();
