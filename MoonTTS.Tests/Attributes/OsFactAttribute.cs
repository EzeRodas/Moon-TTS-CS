using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace MoonTTS.Tests.Attributes;

/* File Structure:
        - OsFactAttribute(TargetOs target)
            - Target : TargetOs
        - OsTheoryAttribute(TargetOs target)
            - Target : TargetOs
        - OsTraitDiscoverer
            - GetTraits(IAttributeInfo traitAttribute) : IEnumerable<KeyValuePair<string, string>>
*/

/* Marks a Fact test as targeting a specific OS; emits Trait("OS", target) for MSBuild VSTest filtering
   and skips safely if invoked directly on a non-matching OS (e.g. IDE "Run All" or Stryker) */
[TraitDiscoverer("MoonTTS.Tests.Attributes.OsTraitDiscoverer", "MoonTTS.Tests")]
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class OsFactAttribute : FactAttribute, ITraitAttribute
{
    /* Target operating system required to execute this test */
    public TargetOs Target { get; }

    /* Initializes the OS-gated fact and sets Skip when the current host does not match */
    public OsFactAttribute(TargetOs target)
    {
        Target = target;
        if (!OsPlatformCheck.IsSupported(target))
            Skip = $"Test requires {target} (not supported on current OS).";
    }
}

/* Marks a Theory test as targeting a specific OS; emits Trait("OS", target) for MSBuild VSTest filtering
   and skips safely if invoked directly on a non-matching OS */
[TraitDiscoverer("MoonTTS.Tests.Attributes.OsTraitDiscoverer", "MoonTTS.Tests")]
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class OsTheoryAttribute : TheoryAttribute, ITraitAttribute
{
    /* Target operating system required to execute this theory */
    public TargetOs Target { get; }

    /* Initializes the OS-gated theory and sets Skip when the current host does not match */
    public OsTheoryAttribute(TargetOs target)
    {
        Target = target;
        if (!OsPlatformCheck.IsSupported(target))
            Skip = $"Test requires {target} (not supported on current OS).";
    }
}

/* Discovers the OS trait emitted by OsFactAttribute and OsTheoryAttribute during xUnit test discovery */
public sealed class OsTraitDiscoverer : ITraitDiscoverer
{
    /* Extracts the TargetOs constructor argument as an xUnit ("OS", "<target>") trait pair */
    public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
    {
        object? arg = traitAttribute.GetConstructorArguments().FirstOrDefault();
        if (arg is TargetOs target)
        {
            yield return new KeyValuePair<string, string>("OS", target.ToString());
        }
        else if (arg is int raw && Enum.IsDefined(typeof(TargetOs), raw))
        {
            yield return new KeyValuePair<string, string>("OS", ((TargetOs)raw).ToString());
        }
    }
}
