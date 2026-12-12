using NUnit.Framework;
using UnityGitControl.Core;

namespace UnityGitControl.Tests
{
    public sealed class PackageReleasesTests
    {
        [Test]
        public void StableInstallSkipsDraftsAndBothKindsOfPrerelease()
        {
            var releases = new[]
            {
                ("v3.0.0", true, false), ("v2.0.0-rc.1", false, false), ("v1.9.9", false, true),
                ("v1.1.10", false, false), ("v1.1.9", false, false), ("v1.1.10", false, false)
            };
            Assert.That(PackageReleases.NewerVersion("1.1.0", releases), Is.EqualTo("1.1.10"));
            Assert.That(PackageReleases.NewerVersion("1.1.10", releases), Is.Null);
        }

        [Test]
        public void ReleaseCandidatesUseNumericOrderingAndGraduateToStable()
        {
            var releases = new[] { ("v0.1.0-rc.10", false, true), ("v0.1.0-rc.9", false, true) };
            Assert.That(PackageReleases.NewerVersion("0.1.0-rc.9", releases), Is.EqualTo("0.1.0-rc.10"));
            Assert.That(PackageReleases.NewerVersion("0.1.0-rc.10", releases), Is.Null);
            Assert.That(PackageReleases.NewerVersion("0.1.0-rc.9", new[]
            {
                ("v0.1.0-rc.11", false, true), ("v0.1.0", false, false), ("v0.1.0-rc.100", false, false),
                ("v0.2.0", false, true)
            }), Is.EqualTo("0.1.0"));
        }

        [Test]
        public void SelectionUsesTheInstalledChannelAcrossUnorderedReleases()
        {
            var releases = new[]
            {
                ("v1.0.0", false, false), ("v10.0.0-rc.1", false, true), ("v9.99.99", false, false)
            };
            Assert.That(PackageReleases.NewerVersion("0.1.0-rc.4", releases), Is.EqualTo("10.0.0-rc.1"));
            Assert.That(PackageReleases.NewerVersion("0.1.0", releases), Is.EqualTo("9.99.99"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("v1.0.0")]
        [TestCase("1.0")]
        [TestCase("01.0.0")]
        [TestCase("1.02.0")]
        [TestCase("1.0.00")]
        [TestCase("1.0.0-rc.01")]
        [TestCase("1.0.0+build")]
        [TestCase("1.0.0\n")]
        [TestCase("1.0.0#other")]
        [TestCase("1.0.0/branch")]
        [TestCase("1.0.0-rc.\u0661")]
        public void InvalidVersionsCannotBeUsedAsTheInstalledVersionOrInTags(string version)
        {
            Assert.That(PackageReleases.IsValidVersion(version), Is.False);
            Assert.That(PackageReleases.NewerVersion(version, new[] { ("v2.0.0", false, false) }), Is.Null);
            Assert.That(PackageReleases.NewerVersion("0.1.0-rc.1", new[] { ("v" + version, false, false) }), Is.Null);
        }

        [Test]
        public void OnlyBoundedProjectTagsWithALowercaseVAreOffered()
        {
            Assert.That(PackageReleases.IsValidVersion("0.1.0-rc.4"), Is.True);
            Assert.That(PackageReleases.IsValidVersion("1.0.0"), Is.True);
            Assert.That(PackageReleases.NewerVersion("0.1.0-rc.1", new[]
            {
                ((string)null, false, false), ("2.0.0", false, false), ("V2.0.0", false, false),
                ("v2.0.0-beta.1", false, true), ("v" + new string('9', 160) + ".0.0", false, false)
            }), Is.Null);
        }
    }
}
