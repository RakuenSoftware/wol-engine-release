using System;
using System.Collections.Generic;
using Wol.Engine.Install;

internal static class InstallationContracts
{
    /// <summary>A pack holding one replacement document installs under the game's key rule; its entry is handed out only
    /// for the original bytes it names; a key the game does not offer, a malformed document, a path outside the pack and
    /// a second install of the same ID are refused and leave nothing behind.</summary>
    public static void CheckContentPack()
    {
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "contract-packs-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(root);
        try
        {
            byte[] original = "original"u8.ToArray(), replacement = "replacement"u8.ToArray();
            string digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(original));
            string Document(string source) => "{\"schema\":1,\"language\":\"en\",\"replacements\":{\"3\":{\"source_sha256\":\"" + source + "\",\"data\":\"" + Convert.ToBase64String(replacement) + "\"}}}";
            string Zip(string id, string key, string file, string document)
            {
                string path = System.IO.Path.Combine(root, id + "-" + Guid.NewGuid().ToString("N") + ".zip");
                using var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
                void Add(string name, string text) { using var writer = new System.IO.StreamWriter(archive.CreateEntry(name).Open()); writer.Write(text); }
                Add("pack.json", "{\"schema\":1,\"id\":\"" + id + "\",\"name\":\"Fixture\",\"assets\":{\"" + key + "\":{\"file\":\"" + file + "\"}}}");
                if (!file.Contains("..")) Add(file, document);
                return path;
            }
            static ContentFormat? Rule(string key) => key.StartsWith("text/", StringComparison.Ordinal) ? ContentFormat.Replacements : null;
            static bool Picture(byte[] data) => false;
            string packs = System.IO.Path.Combine(root, "packs");
            string folder = ContentPackInstaller.Install(Zip("fixture", "text/a", "text/a.json", Document(digest)), packs, Rule, Picture);
            var installed = new ContentReplacements(System.IO.File.ReadAllBytes(System.IO.Path.Combine(folder, "text/a.json")));
            if (installed.Count != 1 || installed.Language != "en" || installed.For(3, original) is not { } data || !data.AsSpan().SequenceEqual(replacement)) throw new InvalidOperationException("An installed replacement must be handed out for its original.");
            if (installed.For(3, "another release"u8) != null || installed.For(4, original) != null) throw new InvalidOperationException("A replacement must not apply to other data.");
            if (!System.IO.File.ReadAllText(System.IO.Path.Combine(folder, "pack.json")).Contains("\"sha256\"")) throw new InvalidOperationException("Installation must record each asset's SHA-256.");
            void Refused(string what, string zip)
            {
                try { ContentPackInstaller.Install(zip, packs, Rule, Picture); }
                catch (System.IO.InvalidDataException) { return; }
                throw new InvalidOperationException("A pack must be refused: " + what);
            }
            Refused("a key the game does not offer", Zip("events", "title_events", "events.json", Document(digest)));
            Refused("a malformed replacement document", Zip("malformed", "text/a", "text/a.json", Document("not-a-digest")));
            Refused("a path outside the pack", Zip("outside", "text/a", "../a.json", Document(digest)));
            Refused("an ID that is already installed", Zip("fixture", "text/a", "text/a.json", Document(digest)));
            if (System.IO.Directory.GetDirectories(packs).Length != 1) throw new InvalidOperationException("A refused pack must leave nothing installed.");

            // The installed set: nothing replaced until enabled; a later enabled pack wins; the fingerprint names the
            // enabled set; a pack whose file changed after installing is left out with its reason.
            string second = ContentPackInstaller.Install(Zip("second", "text/a", "text/a.json", Document(digest).Replace(Convert.ToBase64String(replacement), Convert.ToBase64String("second"u8.ToArray()))), packs, Rule, Picture);
            var none = new ContentPackSet(packs, Rule, Picture, []);
            if (none.Packs.Count != 2 || none.Replacements("text/a") != null || none.Fingerprint != "") throw new InvalidOperationException("Installed packs must replace nothing until enabled.");
            var both = new ContentPackSet(packs, Rule, Picture, ["fixture", "second", "absent"]);
            if (both.Enabled.Count != 2 || both.Replacements("text/a")?.For(3, original) is not { } winner || !winner.AsSpan().SequenceEqual("second"u8)) throw new InvalidOperationException("The later enabled pack must win.");
            var first = new ContentPackSet(packs, Rule, Picture, ["fixture"]);
            if (first.Fingerprint.Length == 0 || first.Fingerprint == both.Fingerprint) throw new InvalidOperationException("The fingerprint must name the enabled set.");
            System.IO.File.AppendAllText(System.IO.Path.Combine(second, "text/a.json"), " ");
            var tampered = new ContentPackSet(packs, Rule, Picture, ["fixture", "second"]);
            if (tampered.Packs.Count != 1 || tampered.Errors.Count != 1 || tampered.Replacements("text/a")?.For(3, original) is not { } kept || !kept.AsSpan().SequenceEqual(replacement)) throw new InvalidOperationException("A changed pack must be left out.");

            // A game file keeps its own name and extension and stands in for the game's file of the same key.
            static ContentFormat? Files(string key) => key.StartsWith("disc/", StringComparison.Ordinal) ? ContentFormat.File : null;
            string filePacks = System.IO.Path.Combine(root, "file-packs");
            ContentPackInstaller.Install(Zip("files", "disc/MENU/NAMES.BIN", "MENU/NAMES.BIN", "game bytes"), filePacks, Files, Picture);
            var files = new ContentPackSet(filePacks, Files, Picture, ["files"]);
            if (files.Replacement("disc/MENU/NAMES.BIN") is not { Format: ContentFormat.File } file || System.IO.File.ReadAllText(file.Path) != "game bytes" || files.Replacement("disc/MENU/OTHER.BIN") != null)
                throw new InvalidOperationException("A pack's game file must stand in for exactly its key.");
        }
        finally { System.IO.Directory.Delete(root, true); }
    }

}
