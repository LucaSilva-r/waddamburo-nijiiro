// The panel left of the lane (lane_left.nulm): one drum's, each of two, the dan dojo's. The right drum's is blue, alone too.
(function() {
    _root.gotoAndStop("solo");
    Wd.on("screen.ready", function() {
        _root.gotoAndStop(Wd.has("dan.rank") ? "dani" : Wd.get("player.side") == 1 ? "duet2p" : Wd.get("play.lanes") != 2 ? "solo" : "duet1p");
    });
})();
