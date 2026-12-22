using FandroSearch.Finders.Matching;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FandroSearch.Finders.Threading {
    public class BaseModernWordFinder {
        private string pattern = null!;
        private bool casesensitive = false;
        private DateTime duration = DateTime.MinValue;
        private FileFilters conditions = new FileFilters();
        private int count = 0;

        // how far a search runs through a file before it looks at the cancellation token again
        private const long CancellationCheckBytes = 1024 * 1024;

        private string? preparedText = null;
        private bool preparedCaseSensitive = false;
        private BytePattern? utf8Pattern = null;
        private BytePattern? utf16LittlePattern = null;
        private BytePattern? utf16BigPattern = null;
        private BytePattern? latin1Pattern = null;

        /// <summary>
        /// Gets or sets the search pattern.
        /// </summary>
        public string Pattern {
            get { return this.pattern; }
            set { this.pattern = value; }
        }

        /// <summary>
        /// Gets or sets whether the search is case-sensitive.
        /// </summary>
        public bool CaseSensitive {
            get { return this.casesensitive; }
            set { this.casesensitive = value; }
        }

        /// <summary>
        /// Gets or sets the duration/timestamp for the search.
        /// </summary>
        public DateTime Duration {
            get { return this.duration; }
            set { this.duration = value; }
        }

        /// <summary>
        /// Gets or sets the file conditions/filters.
        /// </summary>
        public FileFilters Conditions {
            get { return this.conditions; }
            set { this.conditions = value; }
        }

        /// <summary>
        /// Gets or sets the match count.
        /// </summary>
        public int Count {
            get { return this.count; }
            set { this.count = value; }
        }

        /// <summary>
        /// Modern async entry point for search work. Override in derived classes.
        /// </summary>
        public virtual Task DoWorkAsync(IProgress<SearchReport> progress, CancellationToken token) {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Internal work implementation. Override in derived classes.
        /// </summary>
        protected virtual void DoWorkInternal(IProgress<SearchReport> progress, CancellationToken token) {
        }

        /// <summary>
        /// Pre-execution check. Override in derived classes to add validation.
        /// </summary>
        protected virtual bool IsOKToContinue() {
            return true;
        }

        /// <summary>
        /// Encodes the pattern for UTF-8 and, if it has accented characters, for Latin-1. UTF-16 is
        /// only used for files that start with a UTF-16 byte order mark.
        /// </summary>
        private void preparePatterns(string text) {
            if (this.preparedText == text && this.preparedCaseSensitive == this.casesensitive) {
                return;
            }

            this.utf8Pattern = new BytePattern(text, Encoding.UTF8, this.casesensitive, 1);
            this.utf16LittlePattern = new BytePattern(text, Encoding.Unicode, this.casesensitive, 2);
            this.utf16BigPattern = new BytePattern(text, Encoding.BigEndianUnicode, this.casesensitive, 2);

            this.latin1Pattern = !Ascii.IsValid(text) && text.All(c => c <= 0xFF)
                ? new BytePattern(text, Encoding.Latin1, this.casesensitive, 1) : null;

            this.preparedText = text;
            this.preparedCaseSensitive = this.casesensitive;
        }

        /// <summary>
        /// Boyer-Moore-Horspool search using memory-mapped file pointers.
        /// Returns the byte position of the first match, or -1.
        /// </summary>
        unsafe private static long boyerMooreHorspoolPointersLong(BytePattern pattern, byte* ptrMemMap, long size, CancellationToken token) {
            byte[] upper = pattern.Upper;
            byte[] lower = pattern.Lower;
            int[] bad_shift = pattern.BadShift;

            int patlength = pattern.Length;
            int last = patlength - 1;
            long pos = last;
            long nextcheck = 0;

            if (patlength == 0) {
                return -1;
            }

            // pos is always the last byte of the current window
            while (pos < size) {
                // look at the token once per block, not on every step
                if (pos >= nextcheck) {
                    token.ThrowIfCancellationRequested();
                    nextcheck = pos + CancellationCheckBytes;
                }

                int i = last;
                byte* window = ptrMemMap + (pos - last);

                while (i >= 0 && (window[i] == upper[i] || window[i] == lower[i])) {
                    i--;
                }

                if (i < 0 && pattern.Accepts(new ReadOnlySpan<byte>(window, patlength), pos - last)) {
                    return pos - last;
                }

                pos += bad_shift[ptrMemMap[pos]];
            }

            return -1;
        }

        /// <summary>
        /// Searches the mapped file in each encoding that applies to it.
        /// </summary>
        unsafe private long findInView(MemoryMappedViewAccessor accessor, long size, CancellationToken token) {
            byte* ptrMemMap = (byte*)0;

            accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref ptrMemMap);
            try {
                long ret = -1;

                if (size >= 2 && ptrMemMap[0] == 0xFF && ptrMemMap[1] == 0xFE) {
                    ret = boyerMooreHorspoolPointersLong(this.utf16LittlePattern!, ptrMemMap, size, token);
                }
                else if (size >= 2 && ptrMemMap[0] == 0xFE && ptrMemMap[1] == 0xFF) {
                    ret = boyerMooreHorspoolPointersLong(this.utf16BigPattern!, ptrMemMap, size, token);
                }

                if (ret == -1) {
                    ret = boyerMooreHorspoolPointersLong(this.utf8Pattern!, ptrMemMap, size, token);
                }

                if (ret == -1 && this.latin1Pattern != null) {
                    ret = boyerMooreHorspoolPointersLong(this.latin1Pattern, ptrMemMap, size, token);
                }

                return ret;
            }
            finally {
                // without this the file stays mapped (and locked on Windows) until the process ends
                accessor.SafeMemoryMappedViewHandle.ReleasePointer();
            }
        }

        /// <summary>
        /// Finds text in a file using memory-mapped file with Boyer-Moore-Horspool search.
        /// Returns the byte position of the first match, or -1.
        /// </summary>
        protected virtual long FindTextPointersLong(string text, FileInfo file, CancellationToken token) {
            long ret = -1;

            this.preparePatterns(text);

            try {
                using (MemoryMappedFile memfile = MemoryMappedFile.CreateFromFile(
                      file.FullName, FileMode.Open, null, 0, MemoryMappedFileAccess.Read)) {
                    using (MemoryMappedViewAccessor accessor = memfile.CreateViewAccessor(
                        0, file.Length, MemoryMappedFileAccess.Read)) {
                        ret = this.findInView(accessor, file.Length, token);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) {
                Trace.TraceError(ex.Message + " -- " + file.FullName + " - " + file.Length);
            }

            return ret;
        }
    }
}
