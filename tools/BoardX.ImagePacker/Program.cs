using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class Program
{
    private const string PrivateIdentity = "BoardX.Images.Private.SkiaSharp";
    private const string NativeName = "BoardX_Images_Skia_4_159_0";

    private static void Main(string[] args)
    {
        if (args.Length != 4) throw new ArgumentException("Expected SkiaSharp, worker, output directory and native DLL.");
        var output = args[2];
        Directory.CreateDirectory(output);
        using (var skia = AssemblyDefinition.ReadAssembly(args[0]))
        {
            if (skia.Name.Name != "SkiaSharp" || skia.Name.Version != new Version(4, 159, 0, 0))
                throw new InvalidDataException("Unexpected SkiaSharp version.");
            skia.Name.Name = PrivateIdentity;
            skia.Name.PublicKey = Array.Empty<byte>();
            skia.Name.HasPublicKey = false;
            skia.MainModule.Attributes &= ~ModuleAttributes.StrongNameSigned;
            skia.MainModule.Name = PrivateIdentity + ".dll";
            var imports = 0;
            foreach (var module in skia.MainModule.ModuleReferences)
            {
                if (!module.Name.Equals("libSkiaSharp", StringComparison.OrdinalIgnoreCase)
                    && !module.Name.Equals("libSkiaSharp.dll", StringComparison.OrdinalIgnoreCase)) continue;
                module.Name = NativeName + ".dll";
                imports++;
            }
            var literals = 0;
            foreach (var method in AllTypes(skia.MainModule.Types).SelectMany(type => type.Methods).Where(method => method.HasBody))
            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode != OpCodes.Ldstr || instruction.Operand is not string value
                    || !value.Contains("libSkiaSharp", StringComparison.OrdinalIgnoreCase)) continue;
                instruction.Operand = value.Replace("libSkiaSharp", NativeName, StringComparison.OrdinalIgnoreCase);
                literals++;
            }
            if (imports == 0 || literals == 0) throw new InvalidDataException("Missing native bindings.");
            skia.Write(Path.Combine(output, "private.managed.dll"));
            Console.WriteLine($"Image payload: {skia.Name.FullName}, imports={imports}, literals={literals}");
        }
        using (var worker = AssemblyDefinition.ReadAssembly(args[1]))
        {
            var reference = worker.MainModule.AssemblyReferences.Single(item => item.Name == "SkiaSharp");
            reference.Name = PrivateIdentity;
            reference.PublicKeyToken = Array.Empty<byte>();
            reference.PublicKey = Array.Empty<byte>();
            reference.HasPublicKey = false;
            worker.Write(Path.Combine(output, "worker.dll"));
        }
        File.Copy(args[3], Path.Combine(output, "private.native.dll"), true);
        File.WriteAllLines(Path.Combine(output, "hashes.txt"), new[] { "private.native.dll", "private.managed.dll", "worker.dll" }
            .Select(name => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(output, name))))));
    }

    private static IEnumerable<TypeDefinition> AllTypes(IEnumerable<TypeDefinition> types)
    {
        foreach (var type in types)
        {
            yield return type;
            foreach (var nested in AllTypes(type.NestedTypes)) yield return nested;
        }
    }
}
