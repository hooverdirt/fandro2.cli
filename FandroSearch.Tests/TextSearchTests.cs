using System.Text;
using FandroSearch.Finders.Threading;

namespace FandroSearch.Tests;

/// <summary>
/// Tests for the text search itself: pattern lengths, encodings, cancellation and file handles.
/// </summary>
public class TextSearchTests : IDisposable {
    private readonly string _testDirectory;

    public TextSearchTests() {
        this._testDirectory = Path.Combine(Path.GetTempPath(), "FandroSearch.Tests.Text", Guid.NewGuid().ToString());
        Directory.CreateDirectory(this._testDirectory);
    }

    public void Dispose() {
        if (Directory.Exists(this._testDirectory)) {
            Directory.Delete(this._testDirectory, true);
        }
    }

    /// <summary>
    /// Collects reports directly, so none arrive after the search has finished.
    /// </summary>
    private class ReportList : List<SearchReport>, IProgress<SearchReport> {
        public void Report(SearchReport value) {
            this.Add(value);
        }
    }

    /// <summary>
    /// Writes one file, searches it and returns the position of the match, or -1.
    /// </summary>
    private async Task<long> Search(byte[] content, string pattern, bool caseSensitive = false) {
        File.WriteAllBytes(Path.Combine(this._testDirectory, "test.txt"), content);
        FoldersWordFinder finder = new FoldersWordFinder {
            StartFolder = this._testDirectory,
            Mask = "*",
            Pattern = pattern,
            CaseSensitive = caseSensitive
        };
        ReportList reports = new ReportList();
        await finder.DoWorkAsync(reports, CancellationToken.None);
        return reports.OfType<FileMatchReport>().SingleOrDefault()?.Position ?? -1;
    }

    private static byte[] WithBom(Encoding encoding, string text) {
        return encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
    }

    [Theory]
    [InlineData("Q", -1)]
    [InlineData("h", 0)]
    [InlineData("W", 6)]
    [InlineData("d", 10)]
    [InlineData("hello world", 0)]
    [InlineData("WORLD", 6)]
    [InlineData("world!", -1)]
    [InlineData("hello world and more", -1)]
    public async Task Search_ReturnsPosition(string pattern, long expected) {
        Assert.Equal(expected, await this.Search(Encoding.UTF8.GetBytes("hello world"), pattern));
    }

    [Theory]
    [InlineData("h", 0)]
    [InlineData("H", -1)]
    [InlineData("World", -1)]
    public async Task Search_CaseSensitive_ReturnsPosition(string pattern, long expected) {
        Assert.Equal(expected, await this.Search(Encoding.UTF8.GetBytes("hello world"), pattern, true));
    }

    [Fact]
    public async Task Search_AgreesWithIndexOf_OnRandomText() {
        // a small alphabet gives many near misses and repeated characters
        Random random = new Random(12345);
        string RandomText(int length) => new string(Enumerable.Range(0, length).Select(_ => "abAB"[random.Next(4)]).ToArray());

        for (int i = 0; i < 500; i++) {
            string text = RandomText(random.Next(1, 80));
            string pattern = RandomText(random.Next(1, 7));
            bool caseSensitive = random.Next(2) == 0;
            int expected = text.IndexOf(pattern, caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

            long actual = await this.Search(Encoding.UTF8.GetBytes(text), pattern, caseSensitive);

            Assert.True(expected == actual, $"'{pattern}' in '{text}', case sensitive {caseSensitive}: expected {expected}, got {actual}");
        }
    }

    [Theory]
    [InlineData("pay\u00e9e", false, true)]
    [InlineData("PAY\u00c9E", false, true)]
    [InlineData("PAY\u00c9E", true, false)]
    [InlineData("pay\u00e8e", false, false)]
    public async Task Search_AccentedText_AllEncodings(string pattern, bool caseSensitive, bool found) {
        string text = "une facture pay\u00e9e";

        Assert.Equal(found, await this.Search(Encoding.Latin1.GetBytes(text), pattern, caseSensitive) > -1);
        Assert.Equal(found, await this.Search(new UTF8Encoding(false).GetBytes(text), pattern, caseSensitive) > -1);
        Assert.Equal(found, await this.Search(WithBom(Encoding.UTF8, text), pattern, caseSensitive) > -1);
        Assert.Equal(found, await this.Search(WithBom(Encoding.Unicode, text), pattern, caseSensitive) > -1);
        Assert.Equal(found, await this.Search(WithBom(Encoding.BigEndianUnicode, text), pattern, caseSensitive) > -1);
    }

    [Fact]
    public async Task Search_MixedCaseBytes_DoNotMatchAnotherCharacter() {
        // Cyrillic er is D1 80 in lower case and D0 A0 in upper case; D1 A0 is a different letter
        Assert.Equal(-1, await this.Search(Encoding.UTF8.GetBytes("\u0460"), "\u0440"));
        Assert.Equal(0, await this.Search(Encoding.UTF8.GetBytes("\u0420"), "\u0440"));
    }

    [Fact]
    public async Task Search_ReleasesFiles() {
        // Arrange
        string path = Path.Combine(this._testDirectory, "test.txt");

        // Act
        await this.Search(Encoding.UTF8.GetBytes("hello world"), "world");

        // Assert - Windows refuses to overwrite a file that is still mapped
        File.WriteAllText(path, "changed");

        if (OperatingSystem.IsLinux()) {
            Assert.DoesNotContain(path, File.ReadAllText("/proc/self/maps"));
        }
    }

    [Fact]
    public void Search_CancelledToken_StopsInsideFile() {
        // Arrange
        string path = Path.Combine(this._testDirectory, "test.txt");
        File.WriteAllText(path, "hello world");

        // Act & Assert
        Assert.ThrowsAny<OperationCanceledException>(() =>
            new ExposedFinder().Find("world", new FileInfo(path), new CancellationToken(true)));
    }

    private class ExposedFinder : BaseModernWordFinder {
        public long Find(string text, FileInfo file, CancellationToken token) {
            return this.FindTextPointersLong(text, file, token);
        }
    }
}
