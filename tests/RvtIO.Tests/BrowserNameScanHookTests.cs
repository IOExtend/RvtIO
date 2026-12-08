using System.Text;
using System.Text.RegularExpressions;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

// The queue factory of the name scan is static: a test that sets it runs alone.
[CollectionDefinition("BrowserHooks", DisableParallelization = true)]
public sealed class BrowserHookCollection;

[Collection("BrowserHooks")]
public class BrowserNameScanHookTests
{
    [Fact]
    public void ARejectedReplyDoesNotCountTheParameterIdsTwice()
    {
        string path = Path.Combine(Path.GetTempPath(), "rvtio-name-scan-" + Guid.NewGuid().ToString("N") + ".rvt");
        try
        {
            const string parameter = "autodesk.parameter.aec.revit.external.sample-1.0.0";
            byte[] body = [0, 0, 0, 0, .. BitConverter.GetBytes(parameter.Length), .. Encoding.Unicode.GetBytes(parameter), 0, 0];
            CliExitCodeTests.WriteSyntheticRvt(path, CoverageCensusTests.Partition(CoverageCensusTests.Block(false,
                CoverageCensusTests.R(12345, CoverageCensusTests.Body("Plain", body)))));
            string expected = ScanLine();
            Assert.DoesNotContain("ForgeId scan: 0 ", expected);

            var queue = new RejectedQueue();
            BrowserNameScan.QueueFactory = (_, _) => queue;
            try
            {
                Assert.Equal(expected, ScanLine());
                Assert.True(queue.Collected > 0);
            }
            finally { BrowserNameScan.QueueFactory = null; }
        }
        finally { File.Delete(path); }

        string ScanLine()
        {
            var diagnostics = new StringWriter();
            new RvtFileReader(new RvtReaderOptions
            {
                CreatePartitionScratch = () => new MemoryStream(),
                DiagnosticOutput = diagnostics,
            }).Read(path);
            return Regex.Match(diagnostics.ToString(), "ForgeId scan: [^\r\n]*").Value;
        }
    }

    // Takes every chunk and answers with nothing the reader can accept, so the reader scans the chunks itself.
    private sealed class RejectedQueue : BrowserNameScan.IQueue
    {
        public int Capacity => 1;
        internal int Collected { get; private set; }
        public int Submit(ReadOnlySpan<byte> chunk) => 0;

        public byte[] Collect(int ticket)
        {
            Collected++;
            return [];
        }

        public void Dispose() { }
    }
}
