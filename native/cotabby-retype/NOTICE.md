# Third-party notice: uriva/retype (Rust engine)

`native/cotabby-retype` vendors the offline language-detection and neural typo-correction
engine and model files from [uriva/retype](https://github.com/uriva/retype) (`v0.3.9`, commit
`94901a9`), licensed under the MIT License (see `LICENSE-MIT`).

Local changes include safeguards adapted from
[pupontech/retype at 2b678fe](https://github.com/pupontech/retype/tree/2b678fe) (MIT).
The vendored models remain at v0.3.9.

- `detector.rs` protects `tbh`, `sdk` and `otp` from both layout changes and spelling corrections.
- `detector_typo.rs` uses context for ambiguous three-letter swaps and checks nearby-key
  substitutions against the character model and word frequencies.
- `detector_typo.rs`: `suggest_minor_typo` looks single words up in the common-misspelling table,
  which upstream v0.3.9 only uses when splitting joined words.
- `detector_typo.rs`: an uncommon but correct word needs a sentence gain of 10.0 instead of 5.5
  before it is replaced, so `rook`, `trough` and `tart` stay.
- `detector_space_ctx.rs`: the sentence model leaves hyphenated words (`north-east`) alone.
- `ffi.rs`: a known phrase wins, then the word on its own, then the sentence model. Upstream asks
  the model before the word.
- `single_edit_rules.rs` checks competing one-edit spellings, possible compounds and inflections.
  Cotabby keeps its own rules for repeated letters and plurals with a missing silent e.
- Some helpers are `pub(crate)` so the new file can use them.

The short-graze rule needs key timings, which Cotabby does not collect, so it never fires.

Network update checks, issue reporting, system-tray UI, autostart, and OS hook daemon modules
from upstream `uriva/retype` are omitted so that Cotabby keeps a single keyboard hook, a single
credential-field policy gate, and strictly local inference with zero telemetry or cloud calls.
