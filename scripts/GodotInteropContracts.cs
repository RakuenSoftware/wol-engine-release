using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.Loader;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.Contracts;

/// <summary>Qualifies the SDK boundary used by native-backed event data.</summary>
public partial class GodotInteropContracts : Node
{
    public override async void _Ready()
    {
        try
        {
            var assemblies = new List<Assembly> { typeof(Variant).Assembly };
            var metadataContexts = new List<AssemblyLoadContext>();
            foreach (string argument in OS.GetCmdlineUserArgs())
            {
                if (!argument.StartsWith("--additional-api=", StringComparison.Ordinal)) continue;
                string path = argument["--additional-api=".Length..];
                if (!System.IO.Path.IsPathRooted(path)) path = ProjectSettings.GlobalizePath("res://" + path);
                var context = new AssemblyLoadContext("api-qualification-" + metadataContexts.Count, true);
                metadataContexts.Add(context); assemblies.Add(context.LoadFromAssemblyPath(path));
            }
            foreach (var assembly in assemblies)
            {
                var native = assembly.GetType("Godot.NativeInterop.NativeFuncs")!;
                foreach (string name in new[] { "godotsharp_array_destroy", "godotsharp_dictionary_destroy", "godotsharp_variant_destroy" })
                {
                    var method = native.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Single(method => method.Name == name);
                    if (method.GetMethodBody()?.LocalVariables.Any(local => local.IsPinned && local.LocalType.IsByRef) != true)
                        throw new InvalidOperationException(name + " in " + assembly.Location + " passes an unpinned managed interior to native code. Apply patches/godot-4.7.2-interop-pinning.patch to the SDK and qualify the rebuilt GodotSharp API.");
                }
            }
            GD.Print($"GODOT_INTEROP_PIN_CONTRACT_OK callbacks={assemblies.Count * 3} apis={assemblies.Count} managed_interiors_pinned=1");
            foreach (var context in metadataContexts) context.Unload();
            foreach (string text in new[] { "", "command:worldmap.enter", "フェイとシタン", "éΩ\uD7FF\uE000\uFFFF", "start\0end", "星🌟𐐷" })
            {
                using var value = (Variant)text;
                if (value.AsString() != text.Split('\0')[0]) throw new InvalidOperationException("Native string conversion changed Unicode content: " + string.Join(",", text.Select(character => ((int)character).ToString("X4"))) + " -> " + string.Join(",", value.AsString().Select(character => ((int)character).ToString("X4"))));
            }
            using var symbol = (Variant)"command:worldmap.enter";
            for (int warmup = 0; warmup < 256; warmup++) _ = symbol.AsString();
            long stringStarted = GC.GetAllocatedBytesForCurrentThread();
            for (int read = 0; read < 4096; read++) if (symbol.AsString().Length != 22) throw new InvalidOperationException("Native symbol length changed.");
            long stringBytes = GC.GetAllocatedBytesForCurrentThread() - stringStarted;
            if (stringBytes > 4096 * 80) throw new InvalidOperationException("Native symbol reads allocate decoder state: " + stringBytes);
            GD.Print($"GODOT_INTEROP_STRING_CONTRACT_OK unicode=6 reads=4096 allocated={stringBytes}");
            var collector = Task.Run(() =>
            {
                for (int cycle = 0; cycle < 64; cycle++)
                {
                    GC.Collect(2, GCCollectionMode.Forced, true, true);
                    Thread.Sleep(1);
                }
            });
            for (int batch = 0; batch < 32; batch++)
            {
                for (int entry = 0; entry < 256; entry++)
                {
                    var values = new GArray { batch, entry, "collection lifetime" };
                    var record = new GDictionary { ["values"] = values, ["entry"] = entry };
                    if (record["entry"].AsInt32() != entry || values[1].AsInt32() != entry)
                        throw new InvalidOperationException("Collection data changed during compaction.");
                }
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            await collector;
            GC.Collect(); GC.WaitForPendingFinalizers();
            GD.Print("GODOT_INTEROP_LIFETIME_CONTRACT_OK collections=16384 compactions=64 finalizers=1");
            GetTree().Quit();
        }
        catch (Exception exception)
        {
            GD.PushError(exception.ToString());
            GetTree().Quit(1);
        }
    }
}
