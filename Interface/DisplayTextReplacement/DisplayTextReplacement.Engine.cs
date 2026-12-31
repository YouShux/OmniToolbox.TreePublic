using System.Text;
using System.Text.RegularExpressions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace OmniToolbox.TreePublic;

public sealed partial class DisplayTextReplacement
{
    internal sealed class RuleSnapshot
    {
        private const int IMGUI_CACHE_SLOTS  = 512;
        private const int IMGUI_CACHE_MASK   = IMGUI_CACHE_SLOTS - 1;
        private const int REGEX_TIMEOUT_MS   = 50;

        public static RuleSnapshot Empty { get; } = new([], [], [], false, int.MaxValue);

        private readonly CompiledRule[]       rules;
        private readonly byte[][]             literalKeyUtf8;
        private readonly HashSet<int>         invalidRuleIndices;
        private readonly bool                 hasRegexRules;
        private readonly int                  minLiteralKeyUtf8Length;
        private readonly ImGuiUtf8CacheEntry[] imguiCache = new ImGuiUtf8CacheEntry[IMGUI_CACHE_SLOTS];

        private RuleSnapshot
        (
            CompiledRule[] rules,
            byte[][]       literalKeyUtf8,
            HashSet<int>   invalidRuleIndices,
            bool           hasRegexRules,
            int            minLiteralKeyUtf8Length
        )
        {
            this.rules                   = rules;
            this.literalKeyUtf8          = literalKeyUtf8;
            this.invalidRuleIndices      = invalidRuleIndices;
            this.hasRegexRules           = hasRegexRules;
            this.minLiteralKeyUtf8Length = minLiteralKeyUtf8Length;
        }

        public bool HasActiveRules => rules.Length > 0;

        public bool IsRuleInvalid(int ruleIndex) => invalidRuleIndices.Contains(ruleIndex);

        public static RuleSnapshot Build(IReadOnlyList<ReplacementRule> configuredRules)
        {
            if (configuredRules.Count == 0)
            {
                return Empty;
            }

            var compiled        = new List<CompiledRule>(configuredRules.Count);
            var literalKeys     = new List<byte[]>(configuredRules.Count);
            var invalidIndices  = new HashSet<int>();
            var hasRegex        = false;
            var minLiteralBytes = int.MaxValue;

            for (var i = 0; i < configuredRules.Count; i++)
            {
                var rule = configuredRules[i];
                if (!rule.Enabled || string.IsNullOrEmpty(rule.Source))
                {
                    continue;
                }

                if (rule.MatchMode == TextMatchMode.Regex)
                {
                    try
                    {
                        var regex = new Regex(
                            rule.Source,
                            RegexOptions.Compiled | RegexOptions.CultureInvariant,
                            TimeSpan.FromMilliseconds(REGEX_TIMEOUT_MS));
                        compiled.Add(new CompiledRule(rule.Source, rule.Target, TextMatchMode.Regex, regex));
                        hasRegex = true;
                    }
                    catch (ArgumentException)
                    {
                        invalidIndices.Add(i);
                    }

                    continue;
                }

                var keyUtf8 = Encoding.UTF8.GetBytes(rule.Source);
                if (keyUtf8.Length == 0)
                {
                    continue;
                }

                compiled.Add(new CompiledRule(rule.Source, rule.Target, rule.MatchMode, null));
                literalKeys.Add(keyUtf8);
                if (keyUtf8.Length < minLiteralBytes)
                {
                    minLiteralBytes = keyUtf8.Length;
                }
            }

            if (compiled.Count == 0 && invalidIndices.Count == 0)
            {
                return Empty;
            }

            return new RuleSnapshot(
                [.. compiled],
                [.. literalKeys],
                invalidIndices,
                hasRegex,
                minLiteralBytes);
        }

        public bool TryReplacePlainText(string input, out string output)
        {
            output = input;
            if (!HasActiveRules || string.IsNullOrEmpty(input))
            {
                return false;
            }

            var current  = input;
            var modified = false;

            for (var i = 0; i < rules.Length; i++)
            {
                ref readonly var rule = ref rules[i];
                switch (rule.Mode)
                {
                    case TextMatchMode.Contains:
                        if (current.Contains(rule.Source, StringComparison.Ordinal))
                        {
                            var next = current.Replace(rule.Source, rule.Target, StringComparison.Ordinal);
                            if (!string.Equals(next, current, StringComparison.Ordinal))
                            {
                                current  = next;
                                modified = true;
                            }
                        }
                        break;

                    case TextMatchMode.Exact:
                        if (string.Equals(current, rule.Source, StringComparison.Ordinal) &&
                            !string.Equals(current, rule.Target, StringComparison.Ordinal))
                        {
                            current  = rule.Target;
                            modified = true;
                        }
                        break;

                    case TextMatchMode.Regex:
                        if (rule.Regex is null)
                        {
                            break;
                        }

                        try
                        {
                            var next = rule.Regex.Replace(current, rule.Target);
                            if (!string.Equals(next, current, StringComparison.Ordinal))
                            {
                                current  = next;
                                modified = true;
                            }
                        }
                        catch (RegexMatchTimeoutException)
                        {
                            // Skip slow backtracking rule for this input without disrupting rendering.
                        }
                        break;
                }
            }

            if (!modified)
            {
                return false;
            }

            output = current;
            return true;
        }

        public bool TryReplaceSeString(SeString input, out SeString output)
        {
            output = input;
            if (!HasActiveRules || input.Payloads.Count == 0)
            {
                return false;
            }

            List<Payload>? rebuilt = null;
            for (var i = 0; i < input.Payloads.Count; i++)
            {
                var payload = input.Payloads[i];
                if (payload is TextPayload { Text.Length: > 0 } textPayload &&
                    TryReplacePlainText(textPayload.Text, out var replaced))
                {
                    if (rebuilt is null)
                    {
                        rebuilt = new List<Payload>(input.Payloads.Count);
                        for (var prev = 0; prev < i; prev++)
                        {
                            rebuilt.Add(input.Payloads[prev]);
                        }
                    }

                    rebuilt.Add(new TextPayload(replaced));
                    continue;
                }

                rebuilt?.Add(payload);
            }

            if (rebuilt is null)
            {
                return false;
            }

            output = new SeString(rebuilt);
            return true;
        }

        public bool TryReplaceSeStringBytes(ReadOnlySpan<byte> rawBytes, out byte[] encodedNullTerminated)
        {
            encodedNullTerminated = [];
            if (!HasActiveRules || !CouldContainCandidate(rawBytes))
            {
                return false;
            }

            var parsed = SeString.Parse(rawBytes);
            if (!TryReplaceSeString(parsed, out var replaced))
            {
                return false;
            }

            encodedNullTerminated = replaced.EncodeWithNullTerminator();
            return true;
        }

        public bool TryReplaceImGuiUtf8(ReadOnlySpan<byte> utf8Bytes, out byte[] replacedUtf8)
        {
            replacedUtf8 = [];
            if (!HasActiveRules || utf8Bytes.IsEmpty)
            {
                return false;
            }

            if (!hasRegexRules && utf8Bytes.Length < minLiteralKeyUtf8Length)
            {
                return false;
            }

            var hash  = ComputeFnv1a64(utf8Bytes);
            var slot  = (int)(hash & IMGUI_CACHE_MASK);
            var entry = imguiCache[slot];

            if (entry is not null &&
                entry.Hash == hash &&
                entry.SourceUtf8.AsSpan().SequenceEqual(utf8Bytes))
            {
                if (entry.ReplacedUtf8 is null)
                {
                    return false;
                }

                replacedUtf8 = entry.ReplacedUtf8;
                return true;
            }

            byte[]? resultUtf8 = null;
            if (CouldContainCandidate(utf8Bytes))
            {
                var decoded = Encoding.UTF8.GetString(utf8Bytes);
                if (TryReplacePlainText(decoded, out var replaced))
                {
                    resultUtf8 = Encoding.UTF8.GetBytes(replaced);
                }
            }

            imguiCache[slot] = new ImGuiUtf8CacheEntry(hash, utf8Bytes.ToArray(), resultUtf8);
            if (resultUtf8 is null)
            {
                return false;
            }

            replacedUtf8 = resultUtf8;
            return true;
        }

        private bool CouldContainCandidate(ReadOnlySpan<byte> rawBytes)
        {
            if (hasRegexRules)
            {
                return true;
            }

            if (rawBytes.Length < minLiteralKeyUtf8Length)
            {
                return false;
            }

            for (var i = 0; i < literalKeyUtf8.Length; i++)
            {
                if (rawBytes.IndexOf(literalKeyUtf8[i]) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static ulong ComputeFnv1a64(ReadOnlySpan<byte> bytes)
        {
            const ulong offsetBasis = 14695981039346656037UL;
            const ulong prime       = 1099511628211UL;

            var hash = offsetBasis;
            for (var i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= prime;
            }

            return hash;
        }

        private readonly record struct CompiledRule(
            string        Source,
            string        Target,
            TextMatchMode Mode,
            Regex?        Regex);

        private sealed class ImGuiUtf8CacheEntry(ulong hash, byte[] sourceUtf8, byte[]? replacedUtf8)
        {
            public ulong   Hash         { get; } = hash;
            public byte[]  SourceUtf8   { get; } = sourceUtf8;
            public byte[]? ReplacedUtf8 { get; } = replacedUtf8;
        }
    }
}
