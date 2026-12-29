# Waddamburo: Nijiiro frontend

An optional part of [Waddamburo](https://github.com/LucaSilva-r/Waddamburo-public), a standalone rhythm game with screens
of its own. With it, the game can also run on the screens of your own copy of the arcade game's files.

No game files are here, and none are needed to build. Not affiliated with or endorsed by BANDAI NAMCO.

## Building

It is not a program of its own: the engine includes this repository as `games/nijiiro` (a git submodule) and builds it in when
the folder is there.

```sh
git clone --recurse-submodules https://github.com/LucaSilva-r/Waddamburo-public.git
```

Changes here are tested from that checkout; the engine then moves to the new commit.

## Layout

| Folder | What |
| --- | --- |
| `app` | the module: how the engine finds it, its screen flow (compiled into the engine's app) |
| `Waddamburo.Skins.Nijiiro` | the Lua interpreter and screens, lanes, art and sounds |
| `skin` | our ActionScript for its movies, our own buttons and online lobby |
| `tests` | its tests; `tests/app` is compiled into the engine's app tests |

The menus shared with the other games' frontends are the engine's `games/shared/skin`. How modules work:
[frontends.md](https://github.com/LucaSilva-r/Waddamburo-public/blob/staging/docs/development/frontends.md#modules).

## Licence

MIT, see [LICENSE](LICENSE).
