// The dan dojo's soul gauge (tamashii_gauge.nulm): 50 lamps, a glow as each lights, and the line the course asks for. From
// that line on its lamps are the clear ones, and the soul burns when it is full, as on the dan results.
(function() {
    var bar = _root.gauge_mc, shown = 0, target = 0, look = "not_clear";

    function light(gauge, filled) {
        var side = Wd.get("player.side") == 1 ? "lamp_2p" : "lamp_1p";
        var now = filled == 50 ? "fever" : Wd.has("dan.gauge") && gauge * 100 + 0.0001 >= target ? "clear" : "not_clear";
        var lamp = now == "not_clear" ? side : "lamp_clear";
        for (var i = shown + 1; i <= filled; i++) {
            bar["glow_" + i].gotoAndPlay("start");
            bar["glow_" + i].gauge_lamp_glow_type_mc.gotoAndPlay(lamp);
        }
        bar.gauge_lamp_mc.lamp.gotoAndStop(lamp);
        if (now == look) return;
        if (now == "fever") bar.tamashii_mc.gotoAndPlay("fever_start");
        else if (look == "fever") bar.tamashii_mc.gotoAndPlay("fever_end_" + now);
        else bar.tamashii_mc.gotoAndStop(now);
        look = now;
    }
    function fill(gauge) {
        if (gauge == undefined) return;
        var filled = Math.floor(gauge * 50 + 0.000001);
        if (filled == shown) return;
        bar.gauge_lamp_mc.gotoAndStop("gage_" + filled);
        light(gauge, filled);
        shown = filled;
    }
    Wd.on("screen.ready", function() {
        _root.gotoAndStop("dani_enso");
        bar = _root.gauge_mc;
        bar.gauge_bg.gotoAndStop(Wd.get("player.side") == 1 ? "bg_2p" : "bg_1p");
        if (Wd.has("dan.gauge")) {
            target = Wd.get("dan.gauge");
            bar.gotoAndStop("border_" + Math.floor((target + 1) / 2));
            bar.gauge_border.tx_tamashii.tx_tamashii.text = Nijiiro.word("clear_theme_soul_gauge");
            bar.gauge_border.tx_border.text = Nijiiro.requirement("soul_gauge", target);
        }
        shown = 0;
        look = "not_clear";
        bar.tamashii_mc.gotoAndStop(look);
        fill(Wd.get("play.gauge"));
    });
    Wd.on("play.gauge", fill);
})();
