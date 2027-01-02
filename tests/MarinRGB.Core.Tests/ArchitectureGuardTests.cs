using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Core.Lighting;
using MarinRGB.Module.ASRockPolychrome;
using MarinRGB.Module.AsusAura;
using MarinRGB.Module.BuiltInEffects;
using MarinRGB.Module.CorsairNodePro;
using MarinRGB.Module.GigabyteFusion;
using MarinRGB.Module.HyperXQuadCast;
using MarinRGB.Module.LibreHardwareMonitor;
using MarinRGB.Module.LogitechHidPP;
using MarinRGB.Module.RadeonLed;
using MarinRGB.Module.RazerChroma;
using Xunit;

namespace MarinRGB.Core.Tests;

public sealed class ArchitectureGuardTests
{
    private static readonly Assembly AbstractionsAsm = typeof(IRgbDevice).Assembly;
    private static readonly Assembly CoreAsm = typeof(LightingPipeline).Assembly;
    private static readonly Assembly[] ModuleAsms =
    [
        typeof(BuiltInEffectsModule).Assembly,
        typeof(AsusAuraModule).Assembly,
        typeof(GigabyteFusionModule).Assembly,
        typeof(ASRockPolychromeModule).Assembly,
        typeof(CorsairNodeProModule).Assembly,
        typeof(LogitechHidPPModule).Assembly,
        typeof(HyperXQuadCastModule).Assembly,
        typeof(RazerChromaModule).Assembly,
        typeof(RadeonLedModule).Assembly,
        typeof(LibreHardwareMonitorModule).Assembly
    ];

    [Fact]
    public void Abstractions_HasZeroVendorUiOrCoreReferences()
    {
        var refs = AbstractionsAsm.GetReferencedAssemblies().Select(r => r.Name!).ToList();
        Assert.DoesNotContain(refs, r => r.StartsWith("MarinRGB.Core", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.StartsWith("MarinRGB.Module.", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("HidSharp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("LibreHardwareMonitor", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("PresentationFramework", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Core_HasZeroVendorModuleHidOrUiReferences()
    {
        var refs = CoreAsm.GetReferencedAssemblies().Select(r => r.Name!).ToList();
        Assert.DoesNotContain(refs, r => r.StartsWith("MarinRGB.Module.", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("HidSharp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("LibreHardwareMonitor", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("PresentationFramework", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Contains("PresentationCore", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Modules_HaveZeroCrossModuleAndZeroCoreReferences()
    {
        foreach (var asm in ModuleAsms)
        {
            var refs = asm.GetReferencedAssemblies().Select(r => r.Name!).ToList();
            Assert.DoesNotContain(refs, r => r.StartsWith("MarinRGB.Core", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(refs, r => r.Contains("PresentationFramework", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(refs, r => r.StartsWith("MarinRGB.Module.", StringComparison.OrdinalIgnoreCase) && r != asm.GetName().Name);
        }
    }

    [Fact]
    public void CoreAndAbstractions_HaveNoPublicStaticMutableCollections()
    {
        var mutableTypes = new[]
        {
            typeof(List<>),
            typeof(Dictionary<,>),
            typeof(HashSet<>),
            typeof(ConcurrentDictionary<,>),
            typeof(Queue<>),
            typeof(Stack<>)
        };

        bool IsMutableCollectionType(Type t)
        {
            if (t.IsArray) return true;
            return t.IsGenericType && mutableTypes.Contains(t.GetGenericTypeDefinition());
        }

        foreach (var asm in new[] { AbstractionsAsm, CoreAsm })
        {
            foreach (var type in asm.GetExportedTypes())
            {
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    Assert.False(IsMutableCollectionType(field.FieldType), $"Public static mutable field found: {type.FullName}.{field.Name}");
                }

                foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Static))
                {
                    if (IsMutableCollectionType(prop.PropertyType))
                    {
                        Assert.Fail($"Public static mutable collection property found: {type.FullName}.{prop.Name}");
                    }
                    if (prop.SetMethod is { IsPublic: true })
                    {
                        var isCollection = typeof(IEnumerable).IsAssignableFrom(prop.PropertyType) && prop.PropertyType != typeof(string);
                        Assert.False(isCollection, $"Public static mutable collection property found: {type.FullName}.{prop.Name}");
                    }
                }
            }
        }
    }
}
