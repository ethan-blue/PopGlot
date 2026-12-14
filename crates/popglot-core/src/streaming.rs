//! Pure incremental assembly for text-first translation streams.
//!
//! This module deliberately knows nothing about providers or transports. It
//! only separates a random trailer delimiter from visible text and restores
//! protected placeholders without losing characters at chunk boundaries.

use popglot_domain::{ProtectedToken, protected_token_variants};
use serde::{Deserialize, Serialize};

/// Optional metadata emitted after a text-first translation.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default)]
pub struct TranslationMetadata {
    pub detected_source_lang: String,
    pub transcription: String,
    pub explanation: String,
    pub warnings: Vec<String>,
}

/// The final result of [`TextFirstAssembler`].
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct TextFirstResult {
    pub text: String,
    pub metadata: Option<TranslationMetadata>,
    pub warnings: Vec<String>,
}

/// Incrementally separates visible translation text from a JSON trailer.
#[derive(Debug, Clone)]
pub struct TextFirstAssembler {
    delimiter: String,
    pending: String,
    trailer: String,
    body: String,
    matched: bool,
    finished: bool,
}

impl TextFirstAssembler {
    /// Creates an assembler for the request's random delimiter.
    #[must_use]
    pub fn new(delimiter: impl Into<String>) -> Self {
        Self {
            delimiter: delimiter.into(),
            pending: String::new(),
            trailer: String::new(),
            body: String::new(),
            matched: false,
            finished: false,
        }
    }

    /// Supplies another UTF-8 text chunk and returns only newly visible text.
    ///
    /// Before the delimiter is found, only the shortest suffix that can still
    /// be its prefix is held back. Once found, all following text is trailer
    /// data and is never returned as visible text.
    pub fn push(&mut self, chunk: &str) -> String {
        if self.finished || chunk.is_empty() {
            return String::new();
        }
        self.pending.push_str(chunk);
        if self.matched {
            self.trailer.push_str(&self.pending);
            self.pending.clear();
            return String::new();
        }
        self.emit_pending()
    }

    /// Returns the final newly visible delta for a callback, if any.
    ///
    /// Calling this before [`Self::finish`] is the streaming path: the returned
    /// tail has already been appended to the final body, so the later result is
    /// a snapshot rather than text that callers should append again. Calling it
    /// after `finish` returns an empty string.
    pub fn finish_delta(&mut self) -> String {
        if self.finished {
            return String::new();
        }

        self.finished = true;
        if self.matched {
            self.trailer.push_str(&self.pending);
            self.pending.clear();
            String::new()
        } else {
            let tail = std::mem::take(&mut self.pending);
            self.body.push_str(&tail);
            tail
        }
    }

    /// Returns whether the stream delimiter has been matched, meaning the
    /// visible translation body ended cleanly before any trailing metadata.
    #[must_use]
    pub const fn delimiter_matched(&self) -> bool {
        self.matched
    }

    /// Finishes assembly, flushing an unmatched tail and parsing a matched JSON
    /// trailer. Invalid or missing metadata never removes visible body text.
    #[must_use]
    pub fn finish(&mut self) -> TextFirstResult {
        let _ = self.finish_delta();

        let mut warnings = Vec::new();
        let metadata = if self.matched {
            let trailer_json = strip_trailer_fence(&self.trailer);
            if let Ok(metadata) = serde_json::from_str::<TranslationMetadata>(trailer_json) {
                Some(metadata)
            } else {
                warnings.push("补充说明无法读取，译文已保留。".to_owned());
                None
            }
        } else {
            None
        };
        if !self.matched && !self.delimiter.is_empty() {
            warnings.push("未返回补充说明，译文已保留。".to_owned());
        }
        TextFirstResult {
            text: self.body.clone(),
            metadata,
            warnings,
        }
    }

    fn emit_pending(&mut self) -> String {
        if self.delimiter.is_empty() {
            let visible = std::mem::take(&mut self.pending);
            self.body.push_str(&visible);
            return visible;
        }

        if let Some(index) = self.pending.find(&self.delimiter) {
            let mut visible = self.pending[..index].to_owned();
            // The stream protocol puts its delimiter on the next line. Keep a
            // prospective final line ending buffered until this point, then
            // remove exactly that protocol separator. A user-authored final
            // newline remains before it (and therefore remains in the body).
            strip_protocol_separator(&mut visible);
            self.body.push_str(&visible);
            self.pending.drain(..index + self.delimiter.len());
            self.matched = true;
            self.trailer.push_str(&self.pending);
            self.pending.clear();
            return visible;
        }

        let delimiter_keep = longest_suffix_prefix(&self.pending, &self.delimiter);
        let separator_start = protocol_separator_start(&self.pending, delimiter_keep);
        let keep = self.pending.len() - separator_start;
        let visible = self.pending[..separator_start].to_owned();
        self.pending.drain(..self.pending.len() - keep);
        self.body.push_str(&visible);
        visible
    }
}

fn strip_trailer_fence(raw: &str) -> &str {
    let trimmed = raw.trim();
    let Some(after_open) = trimmed.strip_prefix("```") else {
        return trimmed;
    };
    let Some(first_newline) = after_open.find('\n') else {
        return trimmed;
    };
    let info = after_open[..first_newline].trim();
    if !info.is_empty() && !info.eq_ignore_ascii_case("json") {
        return trimmed;
    }
    let body = &after_open[first_newline + 1..];
    body.trim_end()
        .strip_suffix("```")
        .map_or(trimmed, str::trim)
}

#[derive(Debug, Clone)]
struct AcNode {
    /// Raw trie children sorted/searched by byte. Used both during failure-link
    /// construction and for suffix prefix checks without following failure links.
    trie_edges: Vec<(u8, usize)>,
    fail: usize,
    /// Matched variants ending at this state: `(variant_len, token_index, order)`.
    outputs: Vec<(usize, usize, usize)>,
}

impl AcNode {
    fn new() -> Self {
        Self {
            trie_edges: Vec::new(),
            fail: 0,
            outputs: Vec::new(),
        }
    }

    fn find_trie_child(&self, byte: u8) -> Option<usize> {
        self.trie_edges
            .iter()
            .find_map(|&(b, next)| (b == byte).then_some(next))
    }
}

#[derive(Debug, Clone)]
struct VariantMatcher {
    nodes: Vec<AcNode>,
    max_variant_len: usize,
}

impl VariantMatcher {
    fn build(variants: &[Vec<String>]) -> Self {
        let mut nodes = vec![AcNode::new()];
        let mut max_variant_len = 0usize;

        for (token_index, token_variants) in variants.iter().enumerate() {
            for (order, variant) in token_variants.iter().enumerate() {
                if variant.is_empty() {
                    continue;
                }
                max_variant_len = max_variant_len.max(variant.len());
                let mut current = 0usize;
                for &byte in variant.as_bytes() {
                    if let Some(next) = nodes[current].find_trie_child(byte) {
                        current = next;
                    } else {
                        let next_idx = nodes.len();
                        nodes.push(AcNode::new());
                        nodes[current].trie_edges.push((byte, next_idx));
                        current = next_idx;
                    }
                }
                nodes[current]
                    .outputs
                    .push((variant.len(), token_index, order));
            }
        }

        // Compute Aho-Corasick failure links and inherit suffix outputs via BFS.
        let mut queue = std::collections::VecDeque::new();
        let root_edges = nodes[0].trie_edges.clone();
        for (_, child) in root_edges {
            nodes[child].fail = 0;
            queue.push_back(child);
        }

        while let Some(state) = queue.pop_front() {
            let edges = nodes[state].trie_edges.clone();
            for (byte, child_idx) in edges {
                let mut fallback = nodes[state].fail;
                while fallback != 0 && nodes[fallback].find_trie_child(byte).is_none() {
                    fallback = nodes[fallback].fail;
                }
                let fail_target = nodes[fallback].find_trie_child(byte).unwrap_or(0);
                nodes[child_idx].fail = fail_target;
                if fail_target != 0 && !nodes[fail_target].outputs.is_empty() {
                    let inherited = nodes[fail_target].outputs.clone();
                    nodes[child_idx].outputs.extend(inherited);
                }
                queue.push_back(child_idx);
            }
        }

        Self {
            nodes,
            max_variant_len,
        }
    }

    fn step_ac(&self, mut state: usize, byte: u8) -> usize {
        while state != 0 && self.nodes[state].find_trie_child(byte).is_none() {
            state = self.nodes[state].fail;
        }
        self.nodes[state].find_trie_child(byte).unwrap_or(0)
    }

    /// Returns the length in bytes of the longest trailing proper prefix of
    /// any variant at the end of `value`, scanning at most `max_variant_len - 1` bytes.
    fn longest_incomplete_suffix(&self, value: &str) -> usize {
        let max_prefix = self.max_variant_len.saturating_sub(1);
        if max_prefix == 0 || value.is_empty() {
            return 0;
        }
        let mut min_start = value.len().saturating_sub(max_prefix);
        while min_start < value.len() && !value.is_char_boundary(min_start) {
            min_start += 1;
        }
        let tail = &value[min_start..];
        for (rel_start, _) in tail.char_indices() {
            let suffix_bytes = &tail.as_bytes()[rel_start..];
            let mut state = 0usize;
            let mut matched = true;
            for &byte in suffix_bytes {
                if let Some(next) = self.nodes[state].find_trie_child(byte) {
                    state = next;
                } else {
                    matched = false;
                    break;
                }
            }
            if matched && !self.nodes[state].trie_edges.is_empty() {
                return tail.len() - rel_start;
            }
        }
        0
    }

    /// Single-pass earliest match starting strictly before `partial_start`,
    /// breaking ties by `(start, token_index, order)`.
    fn earliest_match(
        &self,
        pending: &str,
        variants: &[Vec<String>],
        partial_start: usize,
    ) -> Option<(usize, usize, usize)> {
        if self.max_variant_len == 0 || pending.is_empty() || partial_start == 0 {
            return None;
        }
        let mut state = 0usize;
        let mut best: Option<(usize, usize, usize)> = None;
        for (idx, &byte) in pending.as_bytes().iter().enumerate() {
            if let Some((best_start, _, _)) = best {
                // No variant can start <= best_start once the scan end exceeds best_start + max_variant_len.
                if idx >= best_start + self.max_variant_len {
                    break;
                }
            }
            state = self.step_ac(state, byte);
            for &(len, token_index, order) in &self.nodes[state].outputs {
                let start = idx + 1 - len;
                if start >= partial_start {
                    continue;
                }
                let candidate = (start, token_index, order);
                if best.is_none_or(|cur| candidate < cur) {
                    best = Some(candidate);
                }
            }
        }
        best.map(|(start, token_index, order)| {
            (start, token_index, variants[token_index][order].len())
        })
    }
}

/// Incrementally restores protected placeholders in streamed text.
#[derive(Debug, Clone)]
pub struct StreamingTokenRestorer {
    tokens: Vec<ProtectedToken>,
    variants: Vec<Vec<String>>,
    matcher: VariantMatcher,
    pending: String,
    restored: String,
    unmatched_stream: String,
    /// Exactly-once bookkeeping: how many times each placeholder echoed.
    match_counts: Vec<usize>,
    finished: bool,
}

impl StreamingTokenRestorer {
    /// Creates a restorer using the domain crate's canonical token mapping.
    #[must_use]
    pub fn new(tokens: &[ProtectedToken]) -> Self {
        let variants: Vec<Vec<String>> = tokens
            .iter()
            .map(|token| protected_token_variants(&token.placeholder))
            .collect();
        let matcher = VariantMatcher::build(&variants);
        Self {
            tokens: tokens.to_vec(),
            variants,
            matcher,
            pending: String::new(),
            restored: String::new(),
            unmatched_stream: String::new(),
            match_counts: vec![0; tokens.len()],
            finished: false,
        }
    }

    /// Creates a restorer directly from [`popglot_domain::ProtectedText`].
    #[must_use]
    pub fn from_protected_text(protected: &popglot_domain::ProtectedText) -> Self {
        Self::new(&protected.tokens)
    }

    /// Supplies a chunk and returns the newly displayable restored delta.
    pub fn push(&mut self, chunk: &str) -> String {
        if self.finished || chunk.is_empty() {
            return String::new();
        }
        self.pending.push_str(chunk);
        self.emit(false)
    }

    /// Finishes and returns the complete restored text plus exactly-once
    /// integrity findings (dropped / duplicated / unknown placeholders).
    #[must_use]
    pub fn finish(&mut self) -> popglot_domain::RestoredText {
        let _ = self.finish_delta();
        // Every known placeholder has been consumed by emit(); whatever
        // placeholder-shaped text remains in the unmatched model output was
        // never issued for this request (excluding restored user literals).
        let unknown =
            popglot_domain::unknown_placeholders_in(&self.unmatched_stream, self.tokens.len());
        popglot_domain::RestoredText {
            text: self.restored.clone(),
            dropped_terms: self
                .tokens
                .iter()
                .enumerate()
                .filter(|(index, _)| self.match_counts[*index] == 0)
                .map(|(_, token)| token.original.clone())
                .collect(),
            duplicated_terms: self
                .tokens
                .iter()
                .enumerate()
                .filter(|(index, _)| self.match_counts[*index] > 1)
                .map(|(_, token)| token.original.clone())
                .collect(),
            unknown_placeholders: unknown,
        }
    }

    /// Returns only the final unbuffered tail, useful when the caller batches
    /// deltas and wants the final call to have the same delta semantics.
    pub fn finish_delta(&mut self) -> String {
        if self.finished {
            return String::new();
        }
        self.finished = true;
        self.emit(true)
    }

    fn emit(&mut self, at_finish: bool) -> String {
        let mut output = String::new();
        loop {
            let Some((start, token_index, variant_len)) = self.earliest_match(at_finish) else {
                let keep = if at_finish {
                    0
                } else {
                    self.matcher.longest_incomplete_suffix(&self.pending)
                };
                let emit_len = self.pending.len() - keep;
                let unmatched = &self.pending[..emit_len];
                output.push_str(unmatched);
                self.unmatched_stream.push_str(unmatched);
                self.pending.drain(..emit_len);
                break;
            };
            let before = &self.pending[..start];
            output.push_str(before);
            self.unmatched_stream.push_str(before);
            self.pending.drain(..start + variant_len);
            output.push_str(&self.tokens[token_index].original);
            self.match_counts[token_index] += 1;
        }
        self.restored.push_str(&output);
        output
    }

    fn earliest_match(&self, at_finish: bool) -> Option<(usize, usize, usize)> {
        // A bare compatibility spelling can be complete while the canonical
        // bracketed spelling is still split across chunks. Do not consume the
        // bare spelling from inside that longer candidate. A complete variant
        // at the end is not partial and must be restored immediately.
        let partial_start = if at_finish {
            self.pending.len()
        } else {
            self.pending.len() - self.matcher.longest_incomplete_suffix(&self.pending)
        };
        self.matcher
            .earliest_match(&self.pending, &self.variants, partial_start)
    }
}

/// Returns the byte offset of the earliest suffix that must remain buffered:
/// a prospective protocol line ending immediately before a delimiter prefix.
fn protocol_separator_start(value: &str, delimiter_keep: usize) -> usize {
    let delimiter_start = value.len() - delimiter_keep;
    let before_delimiter = &value[..delimiter_start];
    if before_delimiter.ends_with("\r\n") {
        delimiter_start - 2
    } else if before_delimiter.ends_with('\n') {
        delimiter_start - 1
    } else {
        delimiter_start
    }
}

fn strip_protocol_separator(value: &mut String) {
    if value.ends_with("\r\n") {
        value.truncate(value.len() - 2);
    } else if value.ends_with('\n') {
        value.truncate(value.len() - 1);
    }
}

fn longest_suffix_prefix(value: &str, pattern: &str) -> usize {
    value
        .char_indices()
        .map(|(index, _)| index)
        .chain(std::iter::once(value.len()))
        .filter(|&start| pattern.starts_with(&value[start..]))
        .map(|start| value.len() - start)
        .max()
        .unwrap_or(0)
}

#[cfg(test)]
mod tests {
    use super::*;
    use popglot_domain::protect_tokens;

    #[test]
    fn delimiter_crosses_chunks_and_metadata_is_hidden() {
        let mut assembler = TextFirstAssembler::new("<<<PG_META_x>>>");
        assert_eq!(assembler.push("中文<<<PG_"), "中文");
        assert_eq!(assembler.push("META_x>>>"), "");
        assert_eq!(assembler.push(r#"{"explanation":"ok"}"#), "");
        let result = assembler.finish();
        assert_eq!(result.text, "中文");
        assert_eq!(result.metadata.unwrap().explanation, "ok");
    }

    #[test]
    fn unmatched_delimiter_tail_is_not_lost() {
        let mut assembler = TextFirstAssembler::new("<<<PG_META_x>>>");
        let mut text = assembler.push("尾<<<PG_");
        text.push_str(&assembler.push("not-a-trailer"));
        let result = assembler.finish();
        assert_eq!(result.text, text);
    }

    #[test]
    fn finish_delta_flushes_an_unmatched_delimiter_tail_once() {
        let mut assembler = TextFirstAssembler::new("<<<PG_META_x>>>");
        assert_eq!(assembler.push("尾<<<PG_"), "尾");
        assert_eq!(assembler.finish_delta(), "<<<PG_");
        assert_eq!(assembler.finish_delta(), "");
        assert_eq!(assembler.finish().text, "尾<<<PG_");
    }

    #[test]
    fn removes_only_the_protocol_line_ending_before_delimiter() {
        let delimiter = "PG_META_0123456789";
        let mut assembler = TextFirstAssembler::new(delimiter);
        assert_eq!(assembler.push("第一行\r\n"), "第一行");
        assert_eq!(assembler.push(&format!("\r\n{delimiter}")), "\r\n");
        assert_eq!(assembler.push("{\"warnings\":[]}"), "");
        let result = assembler.finish();
        assert_eq!(result.text, "第一行\r\n");
        assert!(result.metadata.is_some());
    }

    #[test]
    fn malformed_or_missing_metadata_keeps_body() {
        let mut bad = TextFirstAssembler::new("::meta::");
        assert_eq!(bad.push("正文::meta::{bad"), "正文");
        assert!(bad.finish().metadata.is_none());
        assert_eq!(bad.finish().text, "正文");

        let mut missing = TextFirstAssembler::new("::meta::");
        missing.push("正文");
        let result = missing.finish();
        assert_eq!(result.text, "正文");
        assert_ne!(result.warnings, [] as [String; 0]);

        let mut fenced = TextFirstAssembler::new("::meta::");
        assert_eq!(
            fenced.push("正文::meta::\n```json\n{\"explanation\":\"注释\",\"warnings\":[]}\n```"),
            "正文"
        );
        let fenced_result = fenced.finish();
        assert_eq!(fenced_result.text, "正文");
        assert_eq!(
            fenced_result
                .metadata
                .as_ref()
                .map(|m| m.explanation.as_str()),
            Some("注释")
        );
    }

    #[test]
    fn ordinary_brackets_and_unicode_are_not_consumed() {
        let protected = protect_tokens("const userName = 你好;");
        let mut restorer = StreamingTokenRestorer::new(&protected.tokens);
        let input = "[abc] <tag> ⟦普通⟧ ";
        let mut output = restorer.push(input);
        output.push_str(&restorer.push(&protected.sanitized_text));
        let final_text = restorer.finish().text;
        assert_eq!(final_text, output);
        assert_eq!(output, format!("{input}const userName = 你好;"));
    }

    #[test]
    fn restores_a_complete_token_at_the_end_of_pending_text() {
        let protected = protect_tokens("const answer = getAnswer();");
        let mut restorer = StreamingTokenRestorer::new(&protected.tokens);
        assert_eq!(
            restorer.push(&protected.sanitized_text),
            "const answer = getAnswer();"
        );
        let result = restorer.finish();
        assert_eq!(result.text, "const answer = getAnswer();");
        assert_eq!(result.dropped_terms, [] as [String; 0]);
    }

    #[test]
    fn finish_delta_restores_complete_tokens_before_flushing_plain_tail() {
        let protected = protect_tokens("const answer = getAnswer();");
        let mut restorer = StreamingTokenRestorer::new(&protected.tokens);
        assert_eq!(restorer.push("前缀"), "前缀");
        restorer.pending.push_str(&protected.sanitized_text);
        restorer.pending.push('尾');
        assert_eq!(restorer.finish_delta(), "const answer = getAnswer();尾");
        assert_eq!(restorer.finish().text, "前缀const answer = getAnswer();尾");
    }

    #[test]
    fn reports_dropped_terms_after_finishing() {
        let protected = protect_tokens("const answer = getAnswer();");
        let mut restorer = StreamingTokenRestorer::new(&protected.tokens);
        assert_eq!(restorer.push("译文"), "译文");
        let result = restorer.finish();
        assert_eq!(result.text, "译文");
        assert_eq!(
            result.dropped_terms,
            vec![protected.tokens[0].original.clone()]
        );
    }

    #[test]
    fn duplicated_streamed_placeholder_is_reported() {
        let protected = protect_tokens("const answer = getAnswer();");
        assert_eq!(protected.tokens.len(), 1);
        let mut restorer = StreamingTokenRestorer::new(&protected.tokens);
        let first = restorer.push("答案是 ");
        let second = restorer.push(protected.tokens[0].placeholder.as_str());
        assert_eq!(first, "答案是 ");
        assert_eq!(second, "getAnswer");
        let third = restorer.push("，又是 ");
        let fourth = restorer.push(protected.tokens[0].placeholder.as_str());
        assert_eq!(third, "，又是 ");
        assert_eq!(fourth, "getAnswer");
        let result = restorer.finish();
        assert_eq!(result.duplicated_terms, vec!["getAnswer"]);
        assert_eq!(result.dropped_terms, [] as [String; 0]);
    }

    #[test]
    fn unknown_streamed_placeholder_is_reported() {
        let protected = protect_tokens("const answer = getAnswer();");
        let mut restorer = StreamingTokenRestorer::new(&protected.tokens);
        assert_eq!(restorer.push("看到 [[PG_0009]] 了"), "看到 [[PG_0009]] 了");
        let result = restorer.finish();
        assert_eq!(result.unknown_placeholders, vec!["[[PG_0009]]"]);
        // The real placeholder never arrived, so it is dropped as well.
        assert_eq!(result.dropped_terms, vec!["getAnswer"]);
    }

    #[test]
    fn delimiter_splits_at_every_unicode_boundary() {
        for delimiter in ["<<<PG_META_x>>>", "⟦尾部元数据⟧", "::元数据::"] {
            let wire = format!("中文{delimiter}{{\"warnings\":[]}}");
            for split in wire.char_indices().map(|(index, _)| index) {
                let (left, right) = wire.split_at(split);
                let mut assembler = TextFirstAssembler::new(delimiter);
                let mut deltas = assembler.push(left);
                deltas.push_str(&assembler.push(right));
                let result = assembler.finish();
                assert_eq!(deltas, "中文");
                assert_eq!(result.text, deltas);
                assert!(result.metadata.is_some());
            }
        }
    }

    #[test]
    fn every_token_variant_splits_at_every_unicode_boundary() {
        let protected = protect_tokens("const userName = getUserName();");
        for (token_index, variants) in protected
            .tokens
            .iter()
            .enumerate()
            .map(|(index, token)| (index, protected_token_variants(&token.placeholder)))
        {
            for variant in variants {
                let wire = format!("前{variant}后");
                for split in wire.char_indices().map(|(index, _)| index) {
                    let (left, right) = wire.split_at(split);
                    let mut restorer = StreamingTokenRestorer::new(&protected.tokens);
                    let mut deltas = restorer.push(left);
                    deltas.push_str(&restorer.push(right));
                    let final_text = restorer.finish().text;
                    let expected = format!("前{}后", protected.tokens[token_index].original);
                    assert_eq!(deltas, expected, "variant={variant:?}, split={split}");
                    assert_eq!(final_text, expected, "variant={variant:?}, split={split}");
                }
            }
        }
    }

    #[test]
    fn many_protected_identifiers_stream_fast_and_losslessly_across_chunk_splits() {
        use std::fmt::Write as _;

        let count = 250usize;
        let mut source = String::from("Documentation overview:\n");
        for i in 0..count {
            let _ = write!(
                source,
                "Call `fn_ident_{i:03}()` before checking `cfg_flag_{i:03}` in module `mod_{i:03}`. "
            );
        }
        let protected = protect_tokens(&source);
        assert!(
            protected.tokens.len() >= 250,
            "expected >=250 protected tokens, got {}",
            protected.tokens.len()
        );

        // Stream the protected text across small 7-byte chunks so placeholders straddle chunk boundaries,
        // interspersed with compatibility variant spellings and plain prose.
        let wire = protected.sanitized_text.clone();
        let started = std::time::Instant::now();
        let mut restorer = StreamingTokenRestorer::from_protected_text(&protected);
        let mut streamed = String::new();
        let mut pos = 0;
        while pos < wire.len() {
            let mut end = (pos + 7).min(wire.len());
            while end < wire.len() && !wire.is_char_boundary(end) {
                end += 1;
            }
            streamed.push_str(&restorer.push(&wire[pos..end]));
            pos = end;
        }
        streamed.push_str(&restorer.finish_delta());
        let elapsed = started.elapsed();
        let final_res = restorer.finish();

        assert_eq!(streamed, source);
        assert_eq!(final_res.text, source);
        assert_eq!(final_res.dropped_terms, [] as [String; 0]);
        assert_eq!(final_res.unknown_placeholders, [] as [String; 0]);
        assert!(
            elapsed < std::time::Duration::from_millis(500),
            "250+ token incremental stream restoration took too long: {elapsed:?}"
        );

        // Plain prose with 500 protected identifiers registered must also scan in single-pass O(N).
        let plain_chunk =
            "This technical paragraph contains ordinary prose without placeholders. ".repeat(100);
        let mut plain_restorer = StreamingTokenRestorer::from_protected_text(&protected);
        let plain_started = std::time::Instant::now();
        let mut out = String::new();
        for chunk in plain_chunk.as_bytes().chunks(64) {
            out.push_str(&plain_restorer.push(std::str::from_utf8(chunk).unwrap()));
        }
        out.push_str(&plain_restorer.finish_delta());
        let plain_elapsed = plain_started.elapsed();
        assert_eq!(out, plain_chunk);
        assert!(
            plain_elapsed < std::time::Duration::from_millis(500),
            "plain text stream with 500+ active tokens took too long: {plain_elapsed:?}"
        );
    }
}
