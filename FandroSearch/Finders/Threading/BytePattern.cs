using System;
using System.Collections.Generic;
using System.Text;

namespace FandroSearch.Finders.Threading {
    /// <summary>
    /// A search pattern encoded for one text encoding, with its Boyer-Moore-Horspool shift table.
    /// Built once per search and reused for every file.
    /// </summary>
    internal sealed class BytePattern {
        private readonly string text;
        private readonly Encoding encoding;
        private readonly bool verifyText;

        /// <summary>
        /// Pattern bytes. Every position accepts either Upper[i] or Lower[i];
        /// both are the same for a case-sensitive search.
        /// </summary>
        public byte[] Upper { get; }
        public byte[] Lower { get; }
        public int[] BadShift { get; }

        /// <summary>
        /// Bytes per code unit: a match has to start on a multiple of this (2 for UTF-16).
        /// </summary>
        public int Alignment { get; }

        public int Length {
            get { return this.Upper.Length; }
        }

        public BytePattern(string text, Encoding encoding, bool casesensitive, int alignment) {
            this.text = text;
            this.encoding = encoding;
            this.Alignment = alignment;

            List<byte> upper = new List<byte>();
            List<byte> lower = new List<byte>();

            foreach (Rune rune in text.EnumerateRunes()) {
                byte[] exact = encoding.GetBytes(rune.ToString());
                byte[] u = exact;
                byte[] l = exact;

                if (!casesensitive) {
                    byte[] up = encoding.GetBytes(Rune.ToUpperInvariant(rune).ToString());
                    byte[] low = encoding.GetBytes(Rune.ToLowerInvariant(rune).ToString());

                    // a few characters change length with their case: those only match as typed
                    if (up.Length == low.Length) {
                        u = up;
                        l = low;
                    }
                }

                upper.AddRange(u);
                lower.AddRange(l);
            }

            this.Upper = upper.ToArray();
            this.Lower = lower.ToArray();

            // Outside ASCII, upper and lower case can differ in more than one byte. Mixing those
            // bytes could spell another character, so such a match is checked as text.
            this.verifyText = !casesensitive && !Ascii.IsValid(text);

            this.BadShift = new int[256];
            Array.Fill(this.BadShift, this.Length);

            int last = this.Length - 1;

            for (int i = 0; i < last; i++) {
                this.BadShift[this.Upper[i]] = last - i;
                this.BadShift[this.Lower[i]] = last - i;
            }
        }

        /// <summary>
        /// Final check on a byte match that was found at the given position.
        /// </summary>
        public bool Accepts(ReadOnlySpan<byte> bytes, long position) {
            if (position % this.Alignment != 0) {
                return false;
            }

            return !this.verifyText
                || String.Equals(this.encoding.GetString(bytes), this.text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
