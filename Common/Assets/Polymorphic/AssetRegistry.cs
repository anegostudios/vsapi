using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Vintagestory.API.Common;

/// <summary>
/// Manages registration, retrieval, and building of polymorphic asset types.
/// </summary>
public static class AssetRegistry
{
    public static ILogger? Logger;
    private static readonly Dictionary<Type, IAssetCollection> collections = new();

    public static void Clear()
    {
        collections.Clear();
    }

    /// <summary>
    /// Ensures the collection of type <typeparamref name="TAssetInterface"/> is registered and returns it.
    /// </summary>
    public static AssetCollection<TAssetInterface> Collection<TAssetInterface>()
        where TAssetInterface : IBuildableAsset<IAssetInstance>
    {
        if (collections.TryGetValue(typeof(TAssetInterface), out var existing))
        {
            return (AssetCollection<TAssetInterface>)existing;
        }

        var collection = new AssetCollection<TAssetInterface>(Logger);
        collections[typeof(TAssetInterface)] = collection;
        return collection;
    }

    public static bool TryGetCollectionFor(Type assetInterface, out IAssetCollection collection) => collections.TryGetValue(assetInterface, out collection);

    public static bool TryGetPolymorphicElementsFor(Type assetInterface, out IReadOnlyList<Type> elementTypes)
    {
        if (TryGetCollectionFor(assetInterface, out var collection))
        {
            var types = new List<Type>();

            foreach (var elementType in collection.GetRegisteredElementTypes())
            {
                types.Add(elementType);
            }

            elementTypes = types;
            return true;
        }

        elementTypes = [];
        return false;
    }

    public static IReadOnlyDictionary<string, JObject> BuildJsonSchemas()
    {
        var result = new Dictionary<string, JObject>(StringComparer.Ordinal);

        foreach (var (interfaceType, collection) in collections)
        {
            foreach (var variantType in collection.GetRegisteredVariantTypes())
            {
                var generator = new AssetSchemaGenerator(interfaceType, variantType);
                var schema = generator.Generate();
                var name = $"{interfaceType.Name}.{variantType.Name}";
                result[name] = schema;
            }
        }

        return result;
    }
}
