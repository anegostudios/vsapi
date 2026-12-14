
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Vintagestory.API.Datastructures;

namespace Vintagestory.API.Common
{
    /// <summary>
    /// Caches collectible searches during recipe loading
    /// </summary>
    public sealed class CollectiblePreSearchResultsCache
    {
        public List<CollectibleObject> GetOrCreate(IWorldAccessor world, AssetLocation code, EnumItemClass collectibleType)
        {
            string codeStartsWith = getCodeBeforeWildcard(code.Path);
            string cacheKey = $"{code.Domain}:{codeStartsWith}:{collectibleType}";

            List<CollectibleObject> collectibles = cache.GetOrAdd(cacheKey, _ => search(world, collectibleType, codeStartsWith));

            return collectibles;
        }

        public IReadOnlyList<CollectibleObject> GetOrCreate(IWorldAccessor world, ComplexTagCondition<TagSet> tags)
        {
            if (tags.conditions == null) tags.isDisjunctive = false;

            var matches = tagMatches.GetValue(world, _ => new());
            return matches.GetOrAdd(tags, condition => world.Collectibles
                .Where(collectible => collectible?.Code != null)
                .Where(collectible => condition.Matches(collectible.Tags))
                .ToArray());
        }

        public void Clear()
        {
            cache.Clear();
            tagMatches.Clear();
        }

        private readonly ConcurrentDictionary<string, List<CollectibleObject>> cache = new();
        private readonly ConditionalWeakTable<IWorldAccessor, ConcurrentDictionary<ComplexTagCondition<TagSet>, CollectibleObject[]>> tagMatches = new();

        private static string getCodeBeforeWildcard(string codePath)
        {
            if (string.IsNullOrEmpty(codePath))
            {
                return codePath;
            }

            int wildcardStartIndex = codePath.IndexOfAny(['*', '{', '?']);
            if (wildcardStartIndex >= 0)
            {
                return codePath.Substring(0, wildcardStartIndex);
            }

            return codePath;
        }

        private static List<CollectibleObject> search(IWorldAccessor world, EnumItemClass collectibleType, string codeStartsWith)
        {
            IEnumerable<CollectibleObject> collectibles = collectibleType switch
            {
                EnumItemClass.Block => world.Blocks,
                EnumItemClass.Item => world.Items,
                _ => throw new NotImplementedException()
            };

            return collectibles
                .Where(collectible => !collectible.IsMissing)
                .Where(collectible => collectible.Code?.Path != null && collectible.Code.Path.Contains(codeStartsWith))
                .ToList();
        }
    }
}
