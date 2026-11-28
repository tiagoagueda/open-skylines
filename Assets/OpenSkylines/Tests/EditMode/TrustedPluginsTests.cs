using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// A trusted C# plugin, found in this test assembly by
    /// <see cref="TrustedPluginsTests"/>. Only logs through its context, so it
    /// does nothing to the editor.
    /// </summary>
    public sealed class SampleTrustedPlugin : ITrustedPlugin
    {
        TrustedPluginContext m_Context;

        public void OnLoad(TrustedPluginContext context)
        {
            m_Context = context;
            context.Log("sample loaded");
        }

        public void OnUnload() => m_Context?.Log("sample unloaded");
    }

    /// <summary>
    /// Loading trusted C# plugins (#368): never without a trusted signature and
    /// the player's permission. Unity only. The assembly loader is replaced by
    /// one that records the bytes it is given and returns this test assembly,
    /// so no second copy of it is loaded into the editor.
    /// </summary>
    public class TrustedPluginsTests
    {
        static readonly string Key = new string('c', 64);
        readonly List<byte[]> m_Loaded = new List<byte[]>();

        /// <summary>New bytes for every test: the loader keeps what it loaded by code hash for the whole run.</summary>
        byte[] Dll;

        [SetUp]
        public void SetUp() => Dll = Encoding.ASCII.GetBytes("MZ sample plugin " + System.Guid.NewGuid());

        Assembly LoadThisAssembly(byte[] bytes)
        {
            m_Loaded.Add(bytes);
            return typeof(SampleTrustedPlugin).Assembly;
        }

        ModPackage Package() => ModPackage.FromMemoryBinary(
            "id = \"someone.sample\"\nversion = \"1.0.0\"\nassemblies = [\"bin/Sample.dll\"]\n",
            new Dictionary<string, byte[]> { ["bin/Sample.dll"] = Dll });

        [TearDown]
        public void TearDown()
        {
            TrustedPlugins.Clear();
            m_Loaded.Clear();
        }

        [Test]
        public void NothingLoadsWithoutThePlayersPermission()
        {
            using ModPackage p = Package();
            var log = new List<string>();
            var errors = new List<string>();
            TrustedPlugins.Load(new[] { p }, errors, null, new TrustedCodeConsents(), _ => CodeSignature.Trusted(Key, "Tester"), log.Add, LoadThisAssembly);
            Assert.That(m_Loaded, Is.Empty, "no assembly was even loaded");
            Assert.That(TrustedPlugins.Loaded, Is.Empty);
            Assert.That(log, Is.Empty);
            Assert.That(errors.Single(), Does.Contain("does not load until you allow it"));
            Assert.That(TrustedPlugins.Errors, Has.Member(errors[0]));
        }

        [Test]
        public void NothingLoadsUnlessSignedByATrustedKey()
        {
            using ModPackage p = Package();
            var consents = new TrustedCodeConsents();
            Assert.That(consents.Grant(TrustedCode.Check(p, consents, CodeSignature.Trusted(Key))), Is.True);
            var errors = new List<string>();
            TrustedPlugins.Load(new[] { p }, errors, null, consents, _ => CodeSignature.Untrusted(Key), null, LoadThisAssembly);
            Assert.That(m_Loaded, Is.Empty);
            Assert.That(TrustedPlugins.Loaded, Is.Empty);
            Assert.That(errors.Single(), Does.Contain("not trusted"));

            errors.Clear();
            TrustedPlugins.Load(new[] { p }, errors, null, consents, _ => CodeSignature.None, null, LoadThisAssembly);
            Assert.That(m_Loaded, Is.Empty);
            Assert.That(errors.Single(), Does.Contain("not signed"));

            errors.Clear();
            TrustedPlugins.Load(new[] { p }, errors, null, consents, _ => CodeSignature.Invalid("changed"), null, LoadThisAssembly);
            Assert.That(m_Loaded, Is.Empty);
            Assert.That(errors.Single(), Does.Contain("signature does not match"));
        }

        [Test]
        public void AllowedCodeLoadsFromTheCheckedBytesAndUnloads()
        {
            using ModPackage p = Package();
            var consents = new TrustedCodeConsents();
            Assert.That(consents.Grant(TrustedCode.Check(p, consents, CodeSignature.Trusted(Key))), Is.True);
            var log = new List<string>();
            var errors = new List<string>();
            TrustedPlugins.Load(new[] { p }, errors, null, consents, _ => CodeSignature.Trusted(Key), log.Add, LoadThisAssembly);

            if (!TrustedPlugins.Supported)
            {
                // IL2CPP: refused with a reason, never loaded.
                Assert.That(m_Loaded, Is.Empty);
                Assert.That(errors.Single(), Does.Contain("cannot load C# plugins"));
                return;
            }

            Assert.That(errors, Is.Empty);
            Assert.That(m_Loaded.Single(), Is.EqualTo(Dll), "exactly the bytes that were hashed and allowed");
            Assert.That(TrustedPlugins.Loaded, Is.EqualTo(new[] { "someone.sample/" + typeof(SampleTrustedPlugin).FullName }));
            Assert.That(log, Has.Member("someone.sample: sample loaded"));

            TrustedPlugins.Clear();
            Assert.That(log, Has.Member("someone.sample: sample unloaded"));
            Assert.That(TrustedPlugins.Loaded, Is.Empty);
        }
    }
}
