using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.ScheduledAccess.Scheduling;

/// <summary>
/// La parte de la politica de un usuario que maneja el plugin.
/// </summary>
/// <param name="AllowedTags">Etiquetas permitidas.</param>
/// <param name="BlockedTags">Etiquetas bloqueadas.</param>
/// <param name="EnableAllFolders">Si tiene acceso a todas las bibliotecas.</param>
/// <param name="EnabledFolders">Bibliotecas permitidas cuando no son todas.</param>
public sealed record PolicyState(
    IReadOnlyList<string> AllowedTags,
    IReadOnlyList<string> BlockedTags,
    bool EnableAllFolders,
    IReadOnlyList<Guid> EnabledFolders)
{
    /// <summary>
    /// Compara el contenido, sin importar el orden ni las mayusculas.
    /// </summary>
    /// <remarks>
    /// La igualdad propia del record compara las listas por referencia, asi que
    /// no sirve para saber si hay algo que escribir.
    /// </remarks>
    /// <param name="other">Estado con el que comparar.</param>
    /// <returns><c>true</c> si equivalen.</returns>
    public bool Matches(PolicyState other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return SameTags(AllowedTags, other.AllowedTags)
            && SameTags(BlockedTags, other.BlockedTags)
            && EnableAllFolders == other.EnableAllFolders
            && EnabledFolders.Count == other.EnabledFolders.Count
            && !EnabledFolders.Except(other.EnabledFolders).Any();
    }

    private static bool SameTags(IReadOnlyList<string> left, IReadOnlyList<string> right)
        => left.Count == right.Count
            && !left.Except(right, StringComparer.OrdinalIgnoreCase).Any();
}
