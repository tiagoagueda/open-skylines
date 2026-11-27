using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    public class AssetEditorTests
    {
        /// <summary>A box mesh from (x0, y0, z0) to (x1, y1, z1), with an optional node transform, as glTF JSON plus its binary buffer.</summary>
        static (string json, byte[] bin) Box(double x0, double y0, double z0, double x1, double y1, double z1, string nodeExtra = "", string bufferUri = null)
        {
            var positions = new List<float>();
            for (int c = 0; c < 8; c++)
            {
                positions.Add((float)((c & 1) == 0 ? x0 : x1));
                positions.Add((float)((c & 2) == 0 ? y0 : y1));
                positions.Add((float)((c & 4) == 0 ? z0 : z1));
            }

            ushort[] indices = { 0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3 };
            var bin = new List<byte>();
            foreach (float f in positions) bin.AddRange(BitConverter.GetBytes(f));
            foreach (ushort i in indices) bin.AddRange(BitConverter.GetBytes(i));
            while (bin.Count % 4 != 0) bin.Add(0);

            string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);
            string uri = bufferUri == null ? string.Empty : $"\"uri\":\"{bufferUri}\",";
            string json =
                "{\"asset\":{\"version\":\"2.0\",\"generator\":\"tests\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}]," +
                $"\"nodes\":[{{\"mesh\":0{nodeExtra}}}]," +
                "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":1}]}]," +
                $"\"accessors\":[{{\"bufferView\":0,\"componentType\":5126,\"count\":8,\"type\":\"VEC3\",\"min\":[{F(x0)},{F(y0)},{F(z0)}],\"max\":[{F(x1)},{F(y1)},{F(z1)}]}}," +
                "{\"bufferView\":1,\"componentType\":5123,\"count\":36,\"type\":\"SCALAR\"}]," +
                "\"bufferViews\":[{\"buffer\":0,\"byteOffset\":0,\"byteLength\":96},{\"buffer\":0,\"byteOffset\":96,\"byteLength\":72}]," +
                $"\"buffers\":[{{{uri}\"byteLength\":{bin.Count}}}]}}";
            return (json, bin.ToArray());
        }

        static byte[] Glb(string json, byte[] bin)
        {
            byte[] j = Encoding.UTF8.GetBytes(json);
            int jl = (j.Length + 3) / 4 * 4;
            var o = new List<byte>();
            o.AddRange(Encoding.ASCII.GetBytes("glTF"));
            o.AddRange(BitConverter.GetBytes(2u));
            o.AddRange(BitConverter.GetBytes((uint)(12 + 8 + jl + 8 + bin.Length)));
            o.AddRange(BitConverter.GetBytes((uint)jl));
            o.AddRange(BitConverter.GetBytes(0x4E4F534Au));
            o.AddRange(j);
            for (int i = j.Length; i < jl; i++) o.Add((byte)' ');
            o.AddRange(BitConverter.GetBytes((uint)bin.Length));
            o.AddRange(BitConverter.GetBytes(0x004E4942u));
            o.AddRange(bin);
            return o.ToArray();
        }

        /// <summary>A 12 m by 18 m, 15 m tall building model, centred, standing on the ground.</summary>
        static byte[] House(double scale = 1)
        {
            (string json, byte[] bin) = Box(-6 * scale, 0, -9 * scale, 6 * scale, 15 * scale, 9 * scale);
            return Glb(json, bin);
        }

        static AssetDefinition HouseAsset(GltfInfo model)
        {
            var a = new AssetDefinition { Id = "corner-house", Name = "Corner house", Type = BuildingType.Residential, Zones = AssetDefinition.DefaultZones(BuildingType.Residential), Storeys = 5, Households = 10 };
            a.FitTo(model.Bounds.Scaled(AssetDefinition.UnitsToMetres(a.Units)));
            return a;
        }

        static string TempFolder()
        {
            string dir = Path.Combine(Path.GetTempPath(), "os-asset-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Test]
        public void JsonReadsGltfShapes()
        {
            object o = JsonLite.Parse("{\"a\":[1,2.5,-3e2],\"b\":{\"c\":\"x\\u0041\\n\"},\"t\":true,\"n\":null}");
            Assert.That(JsonLite.Numbers(o, "a"), Is.EqualTo(new[] { 1.0, 2.5, -300.0 }));
            Assert.That(JsonLite.Str(JsonLite.Obj(o, "b"), "c"), Is.EqualTo("xA\n"));
            Assert.Throws<JsonLite.ParseException>(() => JsonLite.Parse("{\"a\":1,}"));
            Assert.Throws<JsonLite.ParseException>(() => JsonLite.Parse("[1] 2"));
        }

        [Test]
        public void GltfIsMeasuredThroughItsNodeTransforms()
        {
            GltfInfo plain = GltfInfo.Read(House());
            Assert.That(plain.IsBinary);
            Assert.That(plain.Bounds.Width, Is.EqualTo(12).Within(1e-6));
            Assert.That(plain.Bounds.Depth, Is.EqualTo(18).Within(1e-6));
            Assert.That(plain.Bounds.Height, Is.EqualTo(15).Within(1e-6));
            Assert.That(plain.Triangles, Is.EqualTo(12));
            Assert.That(plain.MeshCount, Is.EqualTo(1));

            // Scaled by 2, turned a quarter around Y (x and z swap), lifted 1 m.
            double h = Math.Sqrt(0.5);
            (string json, byte[] bin) = Box(-6, 0, -9, 6, 15, 9,
                $",\"scale\":[2,2,2],\"rotation\":[0,{h.ToString("R", CultureInfo.InvariantCulture)},0,{h.ToString("R", CultureInfo.InvariantCulture)}],\"translation\":[0,1,0]");
            GltfInfo moved = GltfInfo.Read(Glb(json, bin));
            Assert.That(moved.Bounds.Width, Is.EqualTo(36).Within(1e-6));
            Assert.That(moved.Bounds.Depth, Is.EqualTo(24).Within(1e-6));
            Assert.That(moved.Bounds.MinY, Is.EqualTo(1).Within(1e-6));
            Assert.That(moved.Bounds.MaxY, Is.EqualTo(31).Within(1e-6));

            (string text, _) = Box(0, 0, 0, 1, 1, 1, bufferUri: "parts/house.bin");
            GltfInfo separate = GltfInfo.Read(Encoding.UTF8.GetBytes(text));
            Assert.That(separate.IsBinary, Is.False);
            Assert.That(separate.ExternalFiles, Is.EqualTo(new[] { "parts/house.bin" }));

            Assert.Throws<FormatException>(() => GltfInfo.Read(Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"1.0\"}}")));
            Assert.Throws<FormatException>(() => GltfInfo.Read(Encoding.UTF8.GetBytes("not json")));
        }

        [Test]
        public void AssetDefinitionsReadBackWhatTheEditorWrites()
        {
            var a = HouseAsset(GltfInfo.Read(House()));
            a.Description = "Five storeys, \"quoted\"";
            a.Jobs = 3;
            a.BasementLevels = 2;
            a.UndergroundDepthMetres = AssetDefinition.DepthFor(2);
            AssetDefinition b = AssetDefinition.Parse(a.ToToml());
            Assert.That(b.ToToml(), Is.EqualTo(a.ToToml()));
            Assert.That(b.Description, Is.EqualTo(a.Description));
            Assert.That(b.WidthMetres, Is.EqualTo(12));
            Assert.That(b.HeightMetres, Is.EqualTo(15));
            Assert.That(b.UndergroundDepthMetres, Is.EqualTo(8.5));
            Assert.That(b.UndergroundFootprint, Has.Count.EqualTo(4));
            Assert.That(b.FootprintArea(), Is.EqualTo(216).Within(1e-9));

            Assert.Throws<ModException>(() => AssetDefinition.Parse("id = \"Bad Id\"\nmodel = \"m.glb\""));
            Assert.Throws<ModException>(() => AssetDefinition.Parse("id = \"a\"\nmodel = \"m.glb\"\nzones = [\"downtown\"]"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse("id = \"a\"\nmodel = \"../m.glb\""));
            Assert.Throws<ModException>(() => AssetDefinition.Parse("id = \"a\"\nmodel = \"m.glb\"\ntype = \"castle\""));
        }

        [Test]
        public void AvailableAndDiscontinuedDatesReadBackAtTheirPrecision()
        {
            Assert.That(AssetDate.TryParse("1966", out AssetDate year) && year == new AssetDate(1966), Is.True);
            Assert.That(AssetDate.TryParse("1966-08", out AssetDate month) && month == new AssetDate(1966, 8), Is.True);
            Assert.That(AssetDate.TryParse(" 1966-08-06 ", out AssetDate day) && day == new AssetDate(1966, 8, 6), Is.True);
            Assert.That((year.Precision, month.Precision, day.Precision), Is.EqualTo((1, 2, 3)));
            Assert.That((year.ToString(), month.ToString(), day.ToString()), Is.EqualTo(("1966", "1966-08", "1966-08-06")));
            foreach (string bad in new[] { "", "66", "1966-8", "1966-13", "1966-00", "1966-02-30", "1966-08-6", "1966/08/06", "August 1966", "0000" })
            {
                Assert.That(AssetDate.TryParse(bad, out _), Is.False, bad);
            }

            Assert.That(AssetDate.TryParse("2024-02-29", out _), Is.True);
            Assert.That(AssetDate.CompareShared(year, day), Is.EqualTo(0));
            Assert.That(AssetDate.CompareShared(new AssetDate(1966, 7), day), Is.LessThan(0));
            Assert.That(AssetDate.CompareShared(new AssetDate(1966, 8, 7), day), Is.GreaterThan(0));

            var a = HouseAsset(GltfInfo.Read(House()));
            Assert.That(a.ToToml(), Does.Not.Contain("available").And.Not.Contain("discontinued"));
            a.Available = new AssetDate(1966, 8, 6);
            a.Discontinued = new AssetDate(1999);
            AssetDefinition b = AssetDefinition.Parse(a.ToToml());
            Assert.That(b.ToToml(), Is.EqualTo(a.ToToml()));
            Assert.That(b.Available, Is.EqualTo(new AssetDate(1966, 8, 6)));
            Assert.That(b.Discontinued, Is.EqualTo(new AssetDate(1999)));
            Assert.That(a.ToToml(), Does.Contain("available = \"1966-08-06\"").And.Contain("discontinued = \"1999\""));

            // A bare year is read too; anything else stops the file loading.
            const string head = "id = \"a\"\nmodel = \"m.glb\"\n";
            Assert.That(AssetDefinition.Parse(head + "available = 1966").Available, Is.EqualTo(new AssetDate(1966)));
            Assert.That(AssetDefinition.Parse(head + "discontinued = \"2001-12\"").Discontinued, Is.EqualTo(new AssetDate(2001, 12)));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(head + "available = \"1966-13\""));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(head + "available = 1966.5"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(head + "discontinued = 0"));
        }

        [Test]
        public void DiscontinuedBeforeAvailableIsAWarning()
        {
            GltfInfo model = GltfInfo.Read(House());
            AssetDefinition a = HouseAsset(model);
            bool Warned() => AssetChecks.Run(a, model).Any(r => r.Code == "dates" && r.Severity == CheckSeverity.Warning);

            a.Available = new AssetDate(1966, 8);
            Assert.That(Warned(), Is.False);
            a.Discontinued = new AssetDate(1966);
            Assert.That(Warned(), Is.False, "same year, less precise: not before");
            a.Discontinued = new AssetDate(1966, 8, 31);
            Assert.That(Warned(), Is.False);
            a.Discontinued = new AssetDate(1966, 7, 31);
            Assert.That(Warned(), Is.True);
            a.Discontinued = new AssetDate(1965);
            Assert.That(Warned(), Is.True);
            Assert.That(AssetChecks.HasErrors(AssetChecks.Run(a, model)), Is.False);
            a.Available = null;
            Assert.That(Warned(), Is.False);
        }

        [Test]
        public void ATrueScaleModelPassesTheChecks()
        {
            GltfInfo model = GltfInfo.Read(House());
            List<CheckResult> results = AssetChecks.Run(HouseAsset(model), model);
            Assert.That(AssetChecks.HasErrors(results), Is.False, string.Join("\n", results));
            Assert.That(results.Where(r => r.Severity == CheckSeverity.Warning), Is.Empty, string.Join("\n", results));
        }

        [Test]
        public void AModelInCentimetresIsCaughtAndConvertedNotScaled()
        {
            GltfInfo model = GltfInfo.Read(House(100));
            var asset = HouseAsset(model);
            List<CheckResult> results = AssetChecks.Run(asset, model);
            Assert.That(results.Any(r => r.Code == "units" && r.Severity == CheckSeverity.Error && r.Message.Contains("cm")), string.Join("\n", results));
            Assert.That(AssetChecks.SuggestUnits(asset, model.Bounds), Is.EqualTo(ModelUnits.Centimetres));

            // On import the storeys are not known yet: the overall size alone picks the units.
            Assert.That(AssetChecks.SuggestUnits(new AssetDefinition { Storeys = 0 }, GltfInfo.Read(House(200)).Bounds), Is.EqualTo(ModelUnits.Centimetres));

            asset.Units = ModelUnits.Centimetres;
            asset.FitTo(model.Bounds.Scaled(AssetDefinition.UnitsToMetres(asset.Units)));
            Assert.That(asset.HeightMetres, Is.EqualTo(15));
            Assert.That(AssetChecks.HasErrors(AssetChecks.Run(asset, model)), Is.False);
        }

        [Test]
        public void ChecksCatchWrongSizesPlacementAndUnderground()
        {
            GltfInfo model = GltfInfo.Read(House());
            var asset = HouseAsset(model);
            asset.HeightMetres = 20;
            Assert.That(AssetChecks.Run(asset, model).Any(r => r.Code == "size" && r.Severity == CheckSeverity.Error));

            asset = HouseAsset(model);
            asset.BasementLevels = 3;
            asset.UndergroundDepthMetres = 4;
            Assert.That(AssetChecks.Run(asset, model).Any(r => r.Code == "underground" && r.Severity == CheckSeverity.Error));

            asset = HouseAsset(model);
            asset.UndergroundFootprint = asset.UndergroundFootprint.Take(2).ToList();
            Assert.That(AssetChecks.Run(asset, model).Any(r => r.Code == "footprint" && r.Severity == CheckSeverity.Error));

            asset = HouseAsset(model);
            asset.Zones.Clear();
            Assert.That(AssetChecks.Run(asset, model).Any(r => r.Code == "zones" && r.Severity == CheckSeverity.Error));

            asset = HouseAsset(model);
            asset.Households = 100;
            Assert.That(AssetChecks.Run(asset, model).Any(r => r.Code == "capacity" && r.Severity == CheckSeverity.Warning));

            (string json, byte[] bin) = Box(10, 2, 10, 22, 17, 28);
            GltfInfo floating = GltfInfo.Read(Glb(json, bin));
            asset = HouseAsset(floating);
            List<CheckResult> results = AssetChecks.Run(asset, floating);
            Assert.That(results.Any(r => r.Code == "ground" && r.Severity == CheckSeverity.Warning), string.Join("\n", results));
            Assert.That(results.Any(r => r.Code == "origin"), string.Join("\n", results));

            (json, bin) = Box(-6, -12, -9, 6, 15, 9);
            GltfInfo deep = GltfInfo.Read(Glb(json, bin));
            asset = HouseAsset(deep);
            Assert.That(asset.HeightMetres, Is.EqualTo(15));
            Assert.That(AssetChecks.Run(asset, deep).Any(r => r.Code == "underground" && r.Severity == CheckSeverity.Error));
            asset.BasementLevels = 3;
            asset.UndergroundDepthMetres = 12;
            Assert.That(AssetChecks.HasErrors(AssetChecks.Run(asset, deep)), Is.False);
        }

        [Test]
        public void ManifestDraftsWriteWhatTheGameReads()
        {
            var draft = new ModManifestDraft
            {
                Id = "tiago.lisbon-houses", Name = "Lisbon houses", Version = "1.2.0", Game = ModManifestDraft.DefaultGameRange(),
                Author = "Tiago", Description = "Pombaline \"blocks\"",
            };
            draft.Dependencies.Add(new KeyValuePair<string, string>("someone.props", "^2.1"));
            draft.Conflicts.Add(new KeyValuePair<string, string>("other.houses", "*"));
            Assert.That(draft.Validate(), Is.Empty);

            ModManifest m = ModManifest.Parse(draft.ToToml());
            Assert.That(m.Id, Is.EqualTo("tiago.lisbon-houses"));
            Assert.That(m.Kind, Is.EqualTo(ModKind.Assets));
            Assert.That(m.Game.Matches(GameVersion.Current));
            Assert.That(m.Dependencies["someone.props"].Text, Is.EqualTo("^2.1"));
            Assert.That(m.Conflicts.ContainsKey("other.houses"));
            Assert.That(ModManifestDraft.From(m).ToToml(), Is.EqualTo(draft.ToToml()));
            Assert.That(draft.PackageFileName, Is.EqualTo("tiago.lisbon-houses-1.2.0.osmod"));

            Assert.That(new ModManifestDraft { Id = "core.houses" }.Validate(), Is.Not.Empty);
            Assert.That(new ModManifestDraft { Id = "a.b", Version = "one" }.Validate(), Is.Not.Empty);
            var clash = new ModManifestDraft { Id = "a.b" };
            clash.Dependencies.Add(new KeyValuePair<string, string>("c.d", "*"));
            clash.Conflicts.Add(new KeyValuePair<string, string>("c.d", "*"));
            Assert.That(clash.Validate(), Is.Not.Empty);
        }

        [Test]
        public void APackageFolderPacksIntoAnOsmodTheGameLoads()
        {
            string root = TempFolder();
            try
            {
                string source = Path.Combine(root, "export");
                Directory.CreateDirectory(source);
                File.WriteAllBytes(Path.Combine(source, "corner.glb"), House());

                // A .gltf with its buffer in a sub-folder, to check the files travel with it.
                (string json, byte[] bin) = Box(-4, 0, -4, 4, 6, 4, bufferUri: "bin/kiosk.bin");
                File.WriteAllText(Path.Combine(source, "kiosk.gltf"), json);
                Directory.CreateDirectory(Path.Combine(source, "bin"));
                File.WriteAllBytes(Path.Combine(source, "bin", "kiosk.bin"), bin);

                string folder = Path.Combine(root, "tiago.lisbon-houses");
                var manifest = new ModManifestDraft { Id = "tiago.lisbon-houses", Name = "Lisbon houses", Version = "0.1.0" };
                AssetPackageFolder.WriteManifest(folder, manifest);
                Assert.That(AssetPackageFolder.CheckAll(folder)[string.Empty].Any(r => r.Code == "assets"));

                var missing = new List<string>();
                string model = AssetPackageFolder.ImportModel(folder, "corner-house", Path.Combine(source, "corner.glb"), missing);
                Assert.That(model, Is.EqualTo("model.glb"));
                var house = HouseAsset(GltfInfo.ReadFile(Path.Combine(source, "corner.glb")));
                house.Model = model;
                AssetPackageFolder.WriteAsset(folder, house);

                string kioskModel = AssetPackageFolder.ImportModel(folder, "kiosk", Path.Combine(source, "kiosk.gltf"), missing);
                Assert.That(missing, Is.Empty);
                var kiosk = new AssetDefinition { Id = "kiosk", Name = "Kiosk", Type = BuildingType.Commercial, Zones = AssetDefinition.DefaultZones(BuildingType.Commercial), Storeys = 2, Jobs = 2, Model = kioskModel };
                kiosk.FitTo(GltfInfo.ReadFile(Path.Combine(source, "kiosk.gltf")).Bounds);
                AssetPackageFolder.WriteAsset(folder, kiosk);

                Dictionary<string, List<CheckResult>> checks = AssetPackageFolder.CheckAll(folder);
                Assert.That(checks.Values.Any(AssetChecks.HasErrors), Is.False, string.Join("\n", checks.SelectMany(c => c.Value)));

                string output = AssetPackageFolder.Pack(folder, Path.Combine(root, "out"));
                Assert.That(Path.GetFileName(output), Is.EqualTo("tiago.lisbon-houses-0.1.0.osmod"));

                using ModPackage packed = ModPackage.Open(output);
                Assert.That(packed.ListFiles(), Is.EqualTo(new[]
                {
                    "assets/corner-house/asset.toml", "assets/corner-house/model.glb",
                    "assets/kiosk/asset.toml", "assets/kiosk/bin/kiosk.bin", "assets/kiosk/kiosk.gltf",
                    "manifest.toml",
                }));
                List<AssetDefinition> assets = AssetDefinition.ReadAll(packed);
                Assert.That(assets.Select(a => a.Id), Is.EqualTo(new[] { "corner-house", "kiosk" }));
                Assert.That(AssetDefinition.FullId(packed.Id, assets[0].Id), Is.EqualTo("tiago.lisbon-houses/corner-house"));

                // A broken asset blocks packing, with the reason.
                house.HeightMetres = 40;
                AssetPackageFolder.WriteAsset(folder, house);
                var e = Assert.Throws<ModException>(() => AssetPackageFolder.Pack(folder, Path.Combine(root, "out")));
                Assert.That(e.Message, Does.Contain("corner-house"));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}
