// docs/settings.md: "EnableToStringFancyCache" and "EnableStaticLookupCache".
// See Generated/.../OrderStatus.FancyEnum.g.cs.
using FancyEnumGenerator.Attributes;

// Both settings index a static array instead of using a switch: faster when a large enum's values vary. They're off by
// default, because each array is allocated the first time it's used and never freed. An enum this small doesn't need
// them; it's here to show the generated code.
// CreateTryFormat needs no cache: it copies from static data in the assembly, allocating nothing.
[FancyEnum(EnableToStringFancyCache = true, CreateTryFormat = true)]
[FancyEnumMemberMappingSettings("FriendlyName", NotDefined = FancyEnumMemberFallbackOption.NameOf, EnableStaticLookupCache = true)]
[FancyEnumMemberMappingSettings<bool>("IsFinal", EnableStaticLookupCache = true)]
public enum OrderStatus
{
    Unknown = 0,

    [FancyEnumMember("FriendlyName", "Waiting for payment")]
    Pending = 1,

    // No mappings: FriendlyName falls back to "Paid" (NameOf), and IsFinal to false.
    Paid = 2,

    [FancyEnumMember("FriendlyName", "On its way")]
    Shipped = 3,

    [FancyEnumMember<bool>("IsFinal", true)]
    Delivered = 4,

    [FancyEnumMember<bool>("IsFinal", true)]
    Cancelled = 5,
}
