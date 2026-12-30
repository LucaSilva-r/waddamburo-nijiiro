// The stage behind the dancers (bg_fever_*.nulm), out from the clear line on.
_root._solidShapes = true; // some fade through a plain white or black sheet
(function() {
    var shown = false;
    Wd.on("play.gaugeCleared", function(cleared) {
        if ((cleared == true) == shown) return;
        shown = !shown;
        _root.gotoAndPlay(shown ? "normal_fever" : "fever_normal");
    });
})();
