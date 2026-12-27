//! Cotabby's own single-word rules, on top of the vendored retype engine: one repeated, swapped,
//! missing or wrong letter. These recover ordinary slips such as `oten`, `signls` and `refuseed`.
//!
//! They only see words on their own, so a word that is known, that reads as two joined words, or
//! that could be meant for the other keyboard layout is left to the rest of the engine.

use rustc_hash::FxHashSet;

use crate::detector::{LanguageDetector, TypoDecision};
use crate::detector_space_ctx::{
    capitalize_first, has_non_prose_char, is_clean_script_token, is_common_prefix, is_title_case,
    py_islower, strip_outer_punct, strip_outer_punct_bounds,
};
use crate::detector_typo::{has_dl1_rival, pick_best, splice_delete, splice_insert, splice_swap};
use crate::keyboard_align::alphabet_chars;
use crate::keycodes::{render_keystrokes, KeyStroke, Layout};
use crate::typo_model::{best_missing_space_split, is_us_uk_spelling_twin, is_valid_morph_form};

/// First letters a Hebrew prefix may double ("ללמוד"), so a repeat there is no slip.
const HEBREW_PROCLITIC_DOUBLES: &str = "בהלמוש";

/// A fix: the new word, its rule, its frequency, and how much more natural it reads.
struct Fix {
    text: String,
    kind: &'static str,
    zipf: f32,
    delta_lm: f32,
}

/// One word under evaluation. `low` is lowercase for English and unchanged for Hebrew.
struct Word<'a> {
    det: &'a LanguageDetector,
    layout: Layout,
    low: String,
    chars: Vec<char>,
    is_title: bool,
    zipf: f32,
}

/// Fixes one slip in a completed word, or returns `None` to leave the word to the other rules.
pub fn suggest_single_edit(det: &LanguageDetector, keys: &[KeyStroke], layout: Layout) -> Option<TypoDecision> {
    let raw = render_keystrokes(keys, layout);
    if raw.starts_with(['-', ':']) || has_non_prose_char(&raw) {
        return None;
    }
    let (start, end) = strip_outer_punct_bounds(&raw, layout);
    let core = &raw[start..end];
    let is_us = layout == Layout::Us;
    let is_title = is_us && is_title_case(core);
    if core.contains(['-', '"', '\'', '.']) || (is_us && !is_title && !py_islower(core)) {
        return None;
    }
    let low = if is_us { core.to_lowercase() } else { core.to_string() };
    let chars: Vec<char> = low.chars().collect();
    if !(3..=24).contains(&chars.len())
        || !is_clean_script_token(&low, layout)
        || det.ignore_words.contains(&low)
        || is_elongated(&chars)
        || (!is_us && is_unmarked_hebrew_acronym(det, &chars))
    {
        return None;
    }
    let zipf = det.wf(layout).zipf(&low);
    if zipf >= if is_us { 3.05 } else { 2.0 }
        || other_layout_zipf(det, keys, layout) >= 2.5
        || det.suggest_missing_space_typo(keys, layout).is_some()
    {
        return None;
    }

    let word = Word { det, layout, low, chars, is_title, zipf };
    let fix = word.missing_double()
        .or_else(|| word.repeat_swap_or_omission())
        .or_else(|| word.wrong_key())
        .filter(|fix| !det.ignore_words.contains(&fix.text))?;
    let fixed = if is_title { capitalize_first(&fix.text) } else { fix.text };
    Some(TypoDecision {
        layout,
        to_text: format!("{}{fixed}{}", &raw[..start], &raw[end..]),
        from_text: raw,
        kind: fix.kind.to_string(),
        reason: format!("typo:{}(z:{zipf:.1}->{:.1}, Δlm:{:+.2})", fix.kind, fix.zipf, fix.delta_lm),
    })
}

impl Word<'_> {
    fn is_us(&self) -> bool {
        self.layout == Layout::Us
    }

    /// A three-letter word short of a double letter: `lok` -> `look`.
    fn missing_double(&self) -> Option<Fix> {
        if !self.is_us() || self.chars.len() != 3 {
            return None;
        }
        let doubled: FxHashSet<String> =
            (0..3).map(|i| splice_insert(&self.chars, i, self.chars[i])).collect();
        // The runner-up only counts when it is itself frequent, hence the filter.
        let frequent = doubled.into_iter().filter(|w| self.det.wf(self.layout).zipf(w) >= 5.3).collect();
        self.pick("omit", &frequent, 5.3, 1.3, 2.65, 0.95)
    }

    fn repeat_swap_or_omission(&self) -> Option<Fix> {
        let n = self.chars.len();
        let mut repeated = FxHashSet::default();
        let mut swapped = FxHashSet::default();
        for i in 0..n - 1 {
            if self.chars[i] != self.chars[i + 1] {
                swapped.insert(splice_swap(&self.chars, i));
            } else if self.is_us()
                || i > 0
                || !HEBREW_PROCLITIC_DOUBLES.contains(self.chars[0])
                || self.chars[2] == self.chars[0]
            {
                repeated.insert(splice_delete(&self.chars, i));
            }
        }
        let mut omitted = FxHashSet::default();
        if n >= 4 && self.zipf <= 2.2 {
            for i in 0..=n {
                omitted.extend(alphabet_chars(self.layout).chars().map(|ch| splice_insert(&self.chars, i, ch)));
            }
        }

        if let Some(fix) = self.repeat_or_swap(&repeated, &swapped) {
            // Possible inflections need a stronger signal when there is
            // another common word a single edit away.
            let (morph, compound) = self.word_forms();
            if morph || compound {
                if self.zipf != 0.0 || n < 5 {
                    return None;
                }
                let uncommon = fix.zipf < 4.2;
                if uncommon && fix.kind != "repeat" && fix.delta_lm < 0.60 {
                    return None;
                }
                if (uncommon || (morph && fix.delta_lm < 0.50))
                    && has_dl1_rival(
                        &self.chars, &self.low, &fix.text, 3.5, &repeated, &swapped, &omitted,
                        self.layout, self.det.wf(self.layout),
                    )
                {
                    return None;
                }
            }
            // `neded` could be `ended` or `needed`, and `fomr` `form` or `from`: the sentence decides.
            let ambiguous = fix.kind == "swap" && self.is_us() && (self.has_omission_rival(&omitted, fix.zipf)
                || (n == 4 && self.zipf == 0.0 && self.has_double_swap_rival(fix.zipf)));
            return (!ambiguous).then_some(fix);
        }
        self.omission(&omitted, &repeated, &swapped)
    }

    fn repeat_or_swap(&self, repeated: &FxHashSet<String>, swapped: &FxHashSet<String>) -> Option<Fix> {
        let n = self.chars.len();
        let unknown = self.zipf == 0.0;
        let has_triple = self.chars.windows(3).any(|w| w[0] == w[1] && w[1] == w[2]);
        let triple_ok = has_triple && self.zipf <= 1.6;
        let mut min_zipf: f32 = match n {
            3 => 4.6,
            7 if unknown => 2.95,
            8.. if unknown => 2.4,
            4 if self.is_us() && unknown => 5.0,
            5 if self.is_us() && unknown => 4.7,
            _ => 3.5,
        };
        let mut min_over: f32 = if n == 3 { 3.2 } else { 2.6 };
        let mut min_dlm: f32 = match n {
            _ if !unknown && !triple_ok => 0.45,
            4 if self.is_us() && unknown && !has_triple => 1.00,
            5 if self.is_us() && unknown && !has_triple => 0.48,
            _ => (0.70 / n as f32).max(0.08),
        };
        // A word people do type now and then needs a very common target.
        if self.is_us() && !unknown && !triple_ok {
            let (z, over, dlm) = if n <= 6 { (6.0, 4.0, 1.35) } else { (4.7, 3.5, 0.50) };
            min_zipf = min_zipf.max(z);
            min_over = min_over.max(over);
            min_dlm = min_dlm.max(dlm);
        }
        if !self.is_us() {
            min_zipf = min_zipf.max(3.7);
            min_dlm = min_dlm.max(if unknown { 0.38 } else { 0.50 });
        }
        let both = repeated.union(swapped).cloned().collect();
        let mut fix = self.pick("swap", &both, min_zipf, 1.0, min_over, min_dlm)?;
        if repeated.contains(&fix.text) {
            fix.kind = "repeat";
        }
        Some(fix)
    }

    /// One missing letter: `signls` -> `signals`.
    fn omission(
        &self,
        omitted: &FxHashSet<String>,
        repeated: &FxHashSet<String>,
        swapped: &FxHashSet<String>,
    ) -> Option<Fix> {
        let n = self.chars.len();
        let unknown = self.zipf == 0.0;
        let (min_zipf, min_over, min_dlm): (f32, f32, f32) = match (self.is_us(), unknown) {
            (true, true) => match n {
                ..=4 => (5.0, 2.8, 0.45),
                5 => (4.8, 2.8, 0.45),
                6 => (3.5, 2.8, 0.35),
                _ => (2.9, 2.8, 0.18),
            },
            (true, false) if n <= 5 => (if n == 5 && !self.is_title { 5.9 } else { 6.0 }, 3.9, 0.60),
            (true, false) => (5.0, 3.5, 0.50),
            (false, _) => (4.6, 2.8, 0.45),
        };
        let fix = self.pick("omit", omitted, min_zipf, 1.3, min_over, min_dlm)?;
        let wf = self.det.wf(self.layout);
        if self.is_us() && !self.supports_omission(&fix, omitted) {
            return None;
        }
        let rival = repeated.iter().chain(swapped).map(|w| wf.zipf(w)).fold(0.0, f32::max);
        (rival < (fix.zipf - 0.5).max(3.5)).then_some(fix)
    }

    /// Check candidate spellings only after a word has passed the cheaper filters.
    fn word_forms(&self) -> (bool, bool) {
        let words = &self.det.typo_engine(self.layout).index.word_to_zipf;
        let morph = is_valid_morph_form(&self.low, self.layout, words, false);
        let compound = self.zipf == 0.0 && best_missing_space_split(&self.low, words).0 >= 4.4;
        (morph, compound)
    }

    fn supports_omission(&self, fix: &Fix, omitted: &FxHashSet<String>) -> bool {
        if self.zipf > 0.0 {
            return fix.delta_lm >= 0.75;
        }
        let n = self.chars.len();
        let (morph, compound) = self.word_forms();
        // Only relax the engine's usual frequency floor for internal omissions.
        let floor = match n {
            4 => 5.8,
            6 => 4.3,
            7 => 3.5,
            _ => 3.1,
        };
        if fix.zipf >= floor && (!(morph || compound) || fix.zipf >= 4.3) {
            return true;
        }
        if self.is_title || !fix.text.starts_with(self.chars[0]) || !fix.text.ends_with(self.chars[n - 1]) {
            return false;
        }
        let wf = self.det.wf(self.layout);
        if n == 4 && omitted.iter().any(|w| w != &fix.text && wf.zipf(w) >= 3.0) {
            return false;
        }
        // A final plural s can follow a missing silent e. In that case the
        // singular ("climate") is evidence for the plural ("climates").
        let singular = fix.text.strip_suffix('s').filter(|stem| {
            stem.strip_suffix('e').is_some_and(|root| self.low.strip_suffix('s') == Some(root))
                && wf.zipf(stem) >= 4.0
        });
        if n >= 6 && fix.delta_lm < 0.75 && singular.is_none() {
            return false;
        }
        let engine = self.det.typo_engine(self.layout);
        !engine.retrieve_and_align(&self.low, 8).iter().any(|(w, z, al)| {
            *z >= fix.zipf && al.dl_ops == 1 && al.sub_adj == 1 && Some(w.as_str()) != singular
        })
    }

    /// The typo model's best candidate, when it is as sure as it was trained to be: `coolinh` -> `cooling`.
    fn wrong_key(&self) -> Option<Fix> {
        if self.is_title || self.zipf >= 2.2 || self.chars.len() < 4 {
            return None;
        }
        let engine = self.det.typo_engine(self.layout);
        let words = &engine.index.word_to_zipf;
        if is_common_prefix(self.det, self.layout, &self.low)
            || is_valid_morph_form(&self.low, self.layout, words, false)
        {
            return None;
        }
        let lm = self.det.lm(self.layout);
        let pred = engine.predict(&self.low, self.zipf, lm, 16)?;
        let align = &pred.align;
        if pred.prob < engine.scorer.as_ref()?.threshold
            || pred.target == self.low
            || (self.is_us() && is_us_uk_spelling_twin(&self.low, &pred.target))
            || (self.zipf > 0.0 && (pred.target_zipf - self.zipf < 2.6 || align.dl_ops > 1))
            || (self.chars.len() <= 6 && (align.sub_far > 0 || align.ins_far > 0))
        {
            return None;
        }
        let delta_lm = lm.mean_log_prob(&pred.target) - lm.mean_log_prob(&self.low);
        Some(Fix { text: pred.target, kind: "ml", zipf: pred.target_zipf, delta_lm })
    }

    fn pick(
        &self,
        kind: &'static str,
        candidates: &FxHashSet<String>,
        min_zipf: f32,
        min_gap: f32,
        min_over: f32,
        min_dlm: f32,
    ) -> Option<Fix> {
        let (wf, lm) = (self.det.wf(self.layout), self.det.lm(self.layout));
        pick_best(
            candidates, &self.low, self.zipf, &mut None, wf, lm, min_zipf, min_gap, min_over, min_dlm, None,
        )
        .map(|(text, zipf, delta_lm)| Fix { text, kind, zipf, delta_lm })
    }

    fn has_omission_rival(&self, omitted: &FxHashSet<String>, winner: f32) -> bool {
        let (wf, lm) = (self.det.wf(self.layout), self.det.lm(self.layout));
        omitted.iter().any(|w| wf.zipf(w) >= winner && lm.mean_log_prob(w) >= -2.35)
    }

    fn has_double_swap_rival(&self, winner: f32) -> bool {
        let wf = self.det.wf(self.layout);
        let mut best: f32 = 0.0;
        for i in 0..self.chars.len() - 1 {
            let once: Vec<char> = splice_swap(&self.chars, i).chars().collect();
            if self.chars[i] == self.chars[i + 1] {
                continue;
            }
            for j in (0..once.len() - 1).filter(|&j| once[j] != once[j + 1]) {
                let twice = splice_swap(&once, j);
                if twice != self.low {
                    best = best.max(wf.zipf(&twice));
                }
            }
        }
        best >= winner || (best >= 5.0 && best >= winner - 1.0)
    }
}

/// `noooo`, `חחחח`: stretched on purpose.
fn is_elongated(chars: &[char]) -> bool {
    chars.len() >= 4 && chars[chars.len() - 4..].windows(2).all(|w| w[0] == w[1])
}

/// Hebrew abbreviations typed without gershayim (`שתפ` for `שת"פ`) are no typos.
fn is_unmarked_hebrew_acronym(det: &LanguageDetector, chars: &[char]) -> bool {
    let marked = |word: &[char]| {
        let (last, rest) = word.split_last().expect("at least three letters");
        det.wf(Layout::Il).zipf(&format!("{}\"{last}", rest.iter().collect::<String>()))
    };
    marked(chars) >= 2.35
        || (chars.len() >= 4 && HEBREW_PROCLITIC_DOUBLES.contains(chars[0]) && marked(&chars[1..]) >= 2.6)
}

/// How common the word is that the same keys spell on the other layout.
fn other_layout_zipf(det: &LanguageDetector, keys: &[KeyStroke], layout: Layout) -> f32 {
    let other = if layout == Layout::Us { Layout::Il } else { Layout::Us };
    let text = render_keystrokes(keys, other);
    det.wf(other).zipf(&strip_outer_punct(&text, other).to_lowercase())
}
