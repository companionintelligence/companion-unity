using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Companion.Core.Qr;
using NUnit.Framework;

namespace Companion.Core.Tests
{
    /// <summary>
    /// The C# port of Project Nayuki's QR Code generator (Runtime/Shared/Qr/QrCode.cs) against the matrices the
    /// TypeScript original makes (Tests/Fixtures~/qr-golden): every module of every vector, bit for bit.
    /// </summary>
    public class QrCodeTests
    {
        /// <summary>The SHA-256 of golden.txt as generate.mjs wrote it (SOURCE.md), with LF line ends: a hand edit fails.</summary>
        public const string GoldenSha256 = "59d91771d6b1529ff28d13cd0dd1c0233601b723cc2a081c676899c78e92cdaa";

        public const string VerificationUri = "https://scan.example.org:5173/authenticate/device?user_code=WDJBMJHT";

        [Test]
        public void TheGoldenFile_IsTheOneGenerated()
        {
            // Line ends are normalized first, so a checkout that turned them into CRLF still matches.
            string text = File.ReadAllText(QrGolden.Path, Encoding.UTF8).Replace("\r\n", "\n");
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(new UTF8Encoding(false).GetBytes(text));
                Assert.AreEqual(GoldenSha256, string.Concat(hash.Select(b => b.ToString("x2"))), "golden.txt changed: regenerate it (SOURCE.md) and update the sum");
            }
        }

        [Test]
        public void TheGoldenFile_HasTheTwoNamedVectors_AndVersionsUpToTen()
        {
            QrGolden.Vector hello = QrGolden.Named("hello-world-m");
            Assert.AreEqual("HELLO WORLD", hello.Text);
            Assert.AreEqual(QrEcc.Medium, hello.ResultEcc);
            QrGolden.Vector uri = QrGolden.Named("verification-uri-m");
            Assert.AreEqual(VerificationUri, uri.Text);
            Assert.AreEqual(QrEcc.Medium, uri.ResultEcc);
            CollectionAssert.IsSubsetOf(new[] { 1, 5, 7, 10 }, QrGolden.All.Select(v => v.Version).Distinct().ToArray());
            CollectionAssert.AreEquivalent(Enumerable.Range(0, 8).ToArray(), QrGolden.All.Select(v => v.ResultMask).Distinct().ToArray(), "every mask is covered");
            CollectionAssert.AreEquivalent(new[] { QrEcc.Low, QrEcc.Medium, QrEcc.Quartile, QrEcc.High }, QrGolden.All.Select(v => v.ResultEcc).Distinct().ToArray());
        }

        [TestCaseSource(typeof(QrGolden), nameof(QrGolden.Names))]
        public void ThePort_MatchesTheTypeScript_BitForBit(string name)
        {
            QrGolden.Vector golden = QrGolden.Named(name);
            QrCode code = QrCode.EncodeBytes(Encoding.UTF8.GetBytes(golden.Text), golden.Ecc, QrCode.MinVersion, QrCode.MaxVersion, golden.Mask, golden.Boost);

            Assert.AreEqual(golden.Version, code.Version, name + ": version");
            Assert.AreEqual(golden.Size, code.Size, name + ": size");
            Assert.AreEqual(golden.ResultEcc, code.ErrorCorrection, name + ": level");
            Assert.AreEqual(golden.ResultMask, code.Mask, name + ": mask (the automatic choice runs the penalty score)");
            int wrong = 0;
            string first = null;
            for (int y = 0; y < golden.Size; y++)
            {
                for (int x = 0; x < golden.Size; x++)
                {
                    if (code.GetModule(x, y) == golden.Dark(x, y)) continue;
                    wrong++;
                    if (first == null) first = "(" + x + ", " + y + ")";
                }
            }
            Assert.AreEqual(0, wrong, name + ": " + wrong + " modules differ, the first at " + first);
        }

        [Test]
        public void EncodeText_IsByteModeOfTheUtf8Bytes_WithTheBoostByDefault()
        {
            QrGolden.Vector boosted = QrGolden.Named("hello-world-m-boost");
            QrCode code = QrCode.EncodeText("HELLO WORLD");
            Assert.AreEqual(boosted.ResultEcc, code.ErrorCorrection, "M is raised to Q: the data still fits version 1");
            for (int y = 0; y < code.Size; y++)
            for (int x = 0; x < code.Size; x++)
                Assert.AreEqual(boosted.Dark(x, y), code.GetModule(x, y));

            QrCode unboosted = QrCode.EncodeText("HELLO WORLD", QrEcc.Medium, boostEcl: false);
            Assert.AreEqual(QrEcc.Medium, unboosted.ErrorCorrection);
            Assert.AreEqual(QrGolden.Named("utf8-m").Version, QrCode.EncodeText(QrGolden.Named("utf8-m").Text, QrEcc.Medium, false).Version);
        }

        /// <summary>The largest byte count each version holds at M, from ISO/IEC 18004's table.</summary>
        [TestCase(1, 14)]
        [TestCase(2, 26)]
        [TestCase(3, 42)]
        [TestCase(4, 62)]
        [TestCase(5, 84)]
        [TestCase(6, 106)]
        [TestCase(7, 122)]
        [TestCase(8, 152)]
        [TestCase(9, 180)]
        [TestCase(10, 213)]
        public void EachVersionUpToTen_HoldsItsCapacity_AtMedium(int version, int capacity)
        {
            var full = new byte[capacity];
            for (int i = 0; i < full.Length; i++) full[i] = (byte)(i * 37 + 11);
            QrCode code = QrCode.EncodeBytes(full, QrEcc.Medium, 1, 40, -1, false);
            Assert.AreEqual(version, code.Version, capacity + " bytes");
            Assert.AreEqual(version * 4 + 17, code.Size);
            Assert.AreEqual(version + 1, QrCode.EncodeBytes(new byte[capacity + 1], QrEcc.Medium, 1, 40, -1, false).Version, "one byte more needs the next version");
            Assert.Throws<ArgumentException>(() => QrCode.EncodeBytes(new byte[capacity + 1], QrEcc.Medium, 1, version, -1, false), "not past maxVersion");
        }

        [Test]
        public void TheFinders_TimingAndDarkModule_AreWhereTheStandardPutsThem()
        {
            QrCode code = QrCode.EncodeText(VerificationUri, QrEcc.Medium, false);
            int n = code.Size;
            foreach (var (cx, cy) in new[] { (3, 3), (n - 4, 3), (3, n - 4) })
            {
                Assert.IsTrue(code.GetModule(cx, cy), "a finder's centre is dark");
                Assert.IsTrue(code.GetModule(cx - 3, cy - 3), "and its outer ring");
                Assert.IsFalse(code.GetModule(cx - 2, cy - 2), "with a light ring between");
            }
            for (int i = 8; i < n - 8; i++) Assert.AreEqual(i % 2 == 0, code.GetModule(i, 6), "the timing pattern alternates");
            Assert.IsTrue(code.GetModule(8, n - 8), "the dark module");
            Assert.IsFalse(code.GetModule(-1, 0), "outside the symbol is light");
            Assert.IsFalse(code.GetModule(n, n));
        }

        [Test]
        public void TooMuchData_Throws_AndBadArgumentsAreRefused()
        {
            Assert.Throws<ArgumentException>(() => QrCode.EncodeBytes(new byte[2332], QrEcc.Medium));
            Assert.AreEqual(40, QrCode.EncodeBytes(new byte[2331], QrEcc.Medium, 1, 40, -1, false).Version, "2331 bytes fill version 40 at M");
            Assert.Throws<ArgumentOutOfRangeException>(() => QrCode.EncodeBytes(new byte[1], QrEcc.Medium, 1, 40, 8));
            Assert.Throws<ArgumentOutOfRangeException>(() => QrCode.EncodeBytes(new byte[1], QrEcc.Medium, 0, 40));
            Assert.Throws<ArgumentNullException>(() => QrCode.EncodeText(null));
        }
    }
}
