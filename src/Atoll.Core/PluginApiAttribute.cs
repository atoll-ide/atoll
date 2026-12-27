using System;

namespace Atoll.Core;

/// <summary>
/// Part of what the IDE promises to plugins (docs/plugin-api.md): on a type — all its public members, on a
/// member — only that one. Atoll.Sdk is promised as a whole and needs no marks; everything else in Atoll.Core
/// and Atoll.Languages may change in any version.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum | AttributeTargets.Delegate
                | AttributeTargets.Constructor | AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Event | AttributeTargets.Field,
    Inherited = false)]
public sealed class PluginApiAttribute : Attribute;
