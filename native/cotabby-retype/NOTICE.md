# Third-party notice: uriva/retype (Rust engine)

`native/cotabby-retype` vendors the offline language-detection and neural typo-correction
engine and model files from [uriva/retype](https://github.com/uriva/retype) (`v0.3.9`, commit
`94901a9`), licensed under the MIT License (see `LICENSE-MIT`).

Local changes to the engine, each marked `Cotabby:` in the source unless it is a file of its own:

- `detector_typo.rs`: `suggest_minor_typo` looks single words up in the common-misspelling table,
  which upstream v0.3.9 only uses when splitting joined words.
- `detector_typo.rs`: an uncommon but correct word needs a sentence gain of 10.0 instead of 5.5
  before it is replaced, so `rook`, `trough` and `tart` stay.
- `detector_space_ctx.rs`: the sentence model leaves hyphenated words (`north-east`) alone.
- `ffi.rs`: a known phrase wins, then the word on its own, then the sentence model. Upstream asks
  the model before the word.
- `single_edit_rules.rs` (new): one repeated, swapped, missing or wrong letter, with thresholds
  earlier retype versions used. v0.3.9 leaves `oten`, `signls` and `refuseed` alone.
- Some helpers are `pub(crate)` so the new file can use them.

The short-graze rule needs key timings, which Cotabby does not collect, so it never fires.

Network update checks, issue reporting, system-tray UI, autostart, and OS hook daemon modules
from upstream `uriva/retype` are omitted so that Cotabby keeps a single keyboard hook, a single
credential-field policy gate, and strictly local inference with zero telemetry or cloud calls.
