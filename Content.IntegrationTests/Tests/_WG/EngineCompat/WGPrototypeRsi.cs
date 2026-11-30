#nullable enable
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._WG.EngineCompat;

/// <summary>Reads a prototype's base sprite RSI on the client, which engine v297 no longer resolves for test prototypes.</summary>
public static class WGPrototypeRsi
{
    /// <summary>Creates the prototype uninitialised on the client, which loads its sprite, reads the base RSI and deletes it.</summary>
    public static RSI? BaseRsi(IEntityManager entities, string prototype)
    {
        var uid = entities.CreateEntityUninitialized(prototype);
        var rsi = entities.GetComponentOrNull<SpriteComponent>(uid)?.BaseRSI;
        entities.DeleteEntity(uid);
        return rsi;
    }
}
