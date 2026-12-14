using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.API.Common
{
    /// <summary>
    /// The base shape for all json objects.
    /// </summary>
    [JsonObject(MemberSerialization.OptIn)]
    public class Shape : IJsonOnDeserialized
    {
        /// <summary>
        /// The collection of textures in the shape. The Dictionary keys are the texture short names, used in each ShapeElementFace
        /// <br/>Note: from game version 1.20.4, this is <b>null on server-side</b> (except during asset loading start-up stage)
        /// </summary>
        [JsonProperty]
        public Dictionary<string, AssetLocation> Textures;

        /// <summary>
        /// The elements of the shape.
        /// </summary>
        [JsonProperty]
        public ShapeElement[] Elements;

        /// <summary>
        /// The animations for the shape.
        /// </summary>
        [JsonProperty]
        public Animation[] Animations;

        public Dictionary<uint, Animation> AnimationsByCrc32 = new Dictionary<uint, Animation>(0);

        /// <summary>
        /// The width of the texture. (default: 16)
        /// </summary>
        [JsonProperty]
        public int TextureWidth = 16;

        /// <summary>
        /// The height of the texture (default: 16)
        /// </summary>
        [JsonProperty]
        public int TextureHeight = 16;

        [JsonProperty]
        public Dictionary<string, int[]> TextureSizes = new Dictionary<string, int[]>();


        public Dictionary<int, AnimationJoint> JointsById = new Dictionary<int, AnimationJoint>(0);

        private HashSet<string> removedElementNames;


        public void OnDeserialized()
        {
            foreach (ShapeElement el in Elements) el.TrimTextureNamesAndResolveFaces();
        }

        [OnDeserialized]
        public void TrimTextureNamesAndResolveFaces(StreamingContext context) => OnDeserialized();

        /// <summary>
        /// Optional load-time diagnostic for explicit face UVs outside the declared texture dimensions.
        /// Call after deserialization when UV debugging is enabled. Oversized UVs can be intentional
        /// for custom rendering, so this only logs warnings and does not modify the shape.
        /// Auto-generated UVs (faces with no UV array) are not checked.
        /// </summary>
        /// <param name="logger">Logger receiving the diagnostics.</param>
        /// <param name="shapeLocation">The source shape asset location, for diagnostics.</param>
        /// <returns>The number of faces with invalid UVs or texture dimensions.</returns>
        public int ValidateUvBounds(ILogger logger, AssetLocation shapeLocation)
        {
            int invalidFaces = 0;
            ValidateElements(Elements, "");
            return invalidFaces;

            void ValidateElements(ShapeElement[] elements, string parentPath)
            {
                if (elements == null) return;

                for (int i = 0; i < elements.Length; i++)
                {
                    ShapeElement element = elements[i];
                    if (element == null) continue;
                    string elementPath = parentPath + element.Name + "[" + i + "]";

                    if (element.FacesResolved != null)
                    {
                        for (int faceIndex = 0; faceIndex < element.FacesResolved.Length; faceIndex++)
                        {
                            ShapeElementFace face = element.FacesResolved[faceIndex];
                            if (face == null || !face.Enabled || face.Uv == null) continue;

                            int width = TextureWidth, height = TextureHeight;
                            if (face.Texture != null && TextureSizes != null && TextureSizes.TryGetValue(face.Texture, out int[] size))
                            {
                                width = size != null && size.Length == 2 ? size[0] : 0;
                                height = size != null && size.Length == 2 ? size[1] : 0;
                            }

                            bool invalid = face.Uv.Length != 4;
                            for (int uvIndex = 0; uvIndex < face.Uv.Length && !invalid; uvIndex++)
                            {
                                float value = face.Uv[uvIndex];
                                int limit = uvIndex % 2 == 0 ? width : height;
                                invalid = float.IsNaN(value) || float.IsInfinity(value) || value < 0 || value > limit;
                            }

                            if (!invalid) continue;
                            invalidFaces++;
                            string facing = faceIndex < BlockFacing.ALLFACES.Length ? BlockFacing.ALLFACES[faceIndex].Code : faceIndex.ToString();

                            logger.Warning(
                                "Invalid Shape UV: {0}, element '{1}', {2} face, texture '{3}': UV [{4}], expected four finite values within U=0..{5}, V=0..{6}",
                                shapeLocation, elementPath, facing, face.Texture, string.Join(", ", face.Uv), width, height
                            );
                        }
                    }

                    ValidateElements(element.Children, elementPath + "/");
                }
            }
        }

        public void ResolveReferences(ILogger errorLogger, string shapeNameForLogging)
        {
            CollectAndResolveReferences(errorLogger, shapeNameForLogging);
        }

        public void ResolveReferences(ILogger errorLogger, string shapeNameForLogging, string[] disableElements)
        {
            CollectAndResolveReferences(errorLogger, shapeNameForLogging, disableElements);
        }

        /// <summary>
        /// Only relevant for UnloadableShape
        /// </summary>
        public virtual void KeepLoaded()
        {
        }

        public Dictionary<string, ShapeElement> CollectAndResolveReferences(ILogger errorLogger, string shapeNameForLogging)
        {
            return CollectAndResolveReferences(errorLogger, shapeNameForLogging, null);
        }

        /// <summary>
        /// Attempts to resolve all references within the shape. Logs missing references them to the errorLogger
        /// </summary>
        /// <param name="errorLogger"></param>
        /// <param name="shapeNameForLogging"></param>
        /// <param name="disableElements"></param>
        public Dictionary<string, ShapeElement> CollectAndResolveReferences(ILogger errorLogger, string shapeNameForLogging, string[] disableElements)
        {
            Dictionary<string, ShapeElement> elementsByName = new Dictionary<string, ShapeElement>();
            var Elements = this.Elements;
            CollectElements(Elements, elementsByName, new HashSet<string>(), errorLogger, shapeNameForLogging);

            var Animations = this.Animations;   // iterating a local reference to an array is quicker, as optimiser then knows the array object is unchanging
            if (Animations != null)
            {
                for (int i = 0; i < Animations.Length; i++)
                {
                    Animation anim = Animations[i];
                    var KeyFrames = anim.KeyFrames;
                    for (int j = 0; j < KeyFrames.Length; j++)
                    {
                        AnimationKeyFrame keyframe = KeyFrames[j];
                        ResolveReferences(errorLogger, shapeNameForLogging, elementsByName, keyframe, disableElements);

                        foreach (AnimationKeyFrameElement kelem in keyframe.Elements.Values)
                        {
                            kelem.Frame = keyframe.Frame;
                        }
                    }

                    if (anim.Code == null || anim.Code.Length == 0)
                    {
                        anim.Code = anim.Name.ToLowerInvariant().Replace(" ", "");
                    }

                    AnimationsByCrc32[AnimationMetaData.GetCrc32(anim.Code)] = anim;
                }
            }

            for (int i = 0; i < Elements.Length; i++)
            {
                Elements[i].ResolveReferences();
            }

            return elementsByName;
        }



        /// <summary>
        /// Prefixes texturePrefixCode to all textures in this shape. Required pre-step for stepparenting. The long arguments StepParentShape() calls this method.
        /// </summary>
        /// <param name="texturePrefixCode"></param>
        /// <param name="damageEffect"></param>
        /// <returns></returns>
        public bool SubclassForStepParenting(string texturePrefixCode, float damageEffect = 0f)
        {
            HashSet<string> textureCodes = new HashSet<string>();

            foreach (var childElem in Elements)
            {
                childElem.WalkRecursive((el) =>
                {
                    el.Name = texturePrefixCode + el.Name;

                    if (damageEffect >= 0) el.DamageEffect = damageEffect;

                    foreach (var face in el.FacesResolved)
                    {
                        if (face == null || !face.Enabled) continue;
                        textureCodes.Add(face.Texture);

                        face.Texture = texturePrefixCode + face.Texture;
                    }
                });
            }

            if (Textures != null)
            {
                var texturesizes = TextureSizes.ToArray();
                TextureSizes.Clear();
                foreach (var val in texturesizes)
                {
                    TextureSizes[texturePrefixCode + val.Key] = val.Value;
                    textureCodes.Remove(val.Key);
                }

                // Set default texturewidth/height for those not in the TextureSizes dict
                foreach (var code in textureCodes)
                {
                    TextureSizes[texturePrefixCode + code] = new int[] { TextureWidth, TextureHeight };
                }
            }

            if (this.Animations != null)
            {
                foreach (var anim in Animations)
                {
                    foreach (var kf in anim.KeyFrames)
                    {
                        Dictionary<string, AnimationKeyFrameElement> scElements = new Dictionary<string, AnimationKeyFrameElement>();
                        foreach (var kelem in kf.Elements)
                        {
                            scElements[texturePrefixCode + kelem.Key] = kelem.Value;
                        }

                        kf.Elements = scElements;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Adds a step parented shape to this shape. If you plan to cache the childShape use the shorter argument method and call SubclassForStepParenting() only once on it
        /// </summary>
        /// <param name="childShape"></param>
        /// <param name="texturePrefixCode"></param>
        /// <param name="childLocationForLogging"></param>
        /// <param name="parentLocationForLogging"></param>
        /// <param name="logger"></param>
        /// <param name="onTexture"></param>
        /// <param name="damageEffect"></param>
        /// <returns></returns>
        public bool StepParentShape(Shape childShape, string texturePrefixCode, string childLocationForLogging, string parentLocationForLogging, ILogger logger, Action<string, AssetLocation> onTexture, float damageEffect = 0)
        {
            childShape.SubclassForStepParenting(texturePrefixCode, damageEffect);
            return StepParentShape(null, childShape.Elements, childShape, childLocationForLogging, parentLocationForLogging, logger, onTexture);
        }

        /// <summary>
        /// Adds a step parented shape to this shape, does not call the required pre-step SubclassForStepParenting()
        /// </summary>
        /// <param name="childShape"></param>
        /// <param name="childLocationForLogging"></param>
        /// <param name="parentLocationForLogging"></param>
        /// <param name="logger"></param>
        /// <param name="onTexture"></param>
        /// <returns></returns>
        public bool StepParentShape(Shape childShape, string childLocationForLogging, string parentLocationForLogging, ILogger logger, Action<string, AssetLocation> onTexture)
        {
            return StepParentShape(null, childShape.Elements, childShape, childLocationForLogging, parentLocationForLogging, logger, onTexture);
        }

        private bool StepParentShape(ShapeElement parentElem, ShapeElement[] elements, Shape childShape, string childLocationForLogging, string parentLocationForLogging, ILogger logger, Action<string, AssetLocation> onTexture)
        {
            bool anyElementAdded = false;
            foreach (var childElem in elements)
            {
                ShapeElement stepparentElem;

                if (childElem.Children != null)
                {
                    bool added = StepParentShape(childElem, childElem.Children, childShape, childLocationForLogging, parentLocationForLogging, logger, onTexture);
                    anyElementAdded |= added;
                }

                if (childElem.StepParentName != null)
                {
                    stepparentElem = GetElementByName(childElem.StepParentName, StringComparison.InvariantCultureIgnoreCase);
                    if (stepparentElem == null)
                    {
                        if (removedElementNames?.Contains(childElem.StepParentName) == true) continue;
                        logger.Warning("Step parented shape {0} requires step parent element with name {1}, but no such element was found in parent shape {2}. Will not be visible.", childLocationForLogging, childElem.StepParentName, parentLocationForLogging);
                        continue;
                    }
                }
                else
                {
                    if (parentElem == null)
                    {
                        logger.Warning("Step parented shape {0} did not define a step parent element for parent shape {1}. Will not be visible.", childLocationForLogging, parentLocationForLogging);
                    }
                    continue;
                }

                if (parentElem != null)
                {
                    parentElem.Children = parentElem.Children.Remove(childElem);
                }

                if (stepparentElem.Children == null)
                {
                    stepparentElem.Children = new ShapeElement[] { childElem };
                }
                else
                {
                    stepparentElem.Children = stepparentElem.Children.Append(childElem);
                }

                childElem.ParentElement = stepparentElem;

                childElem.SetJointIdRecursive(stepparentElem.JointId);

                anyElementAdded = true;
            }

                                    // Merge animations and textures only in the root call of this method
            if (!anyElementAdded || parentElem != null) return anyElementAdded;


            if (childShape.Animations != null && Animations != null)
            {
                foreach (var gearAnim in childShape.Animations)
                {
                    var entityAnim = Animations.FirstOrDefault(anim => anim.Code == gearAnim.Code);
                    if (entityAnim == null) continue;

                    var gearKeyFrames = gearAnim.KeyFrames;
                    for (int gi = 0; gi < gearKeyFrames.Length; gi++)
                    {
                        var gearKeyFrame = gearKeyFrames[gi];
                        var entityKeyFrame = getOrCreateKeyFrame(entityAnim, gearKeyFrame.Frame);

                        foreach (var val in gearKeyFrame.Elements)
                        {
                            entityKeyFrame.Elements[val.Key] = val.Value;
                        }
                    }
                }
            }

            if (childShape.Textures != null)
            {
                foreach (var val in childShape.Textures)
                {
                    onTexture(val.Key, val.Value);
                }

                foreach (var val in childShape.TextureSizes)
                {
                    TextureSizes[val.Key] = val.Value;
                }

                // if (childShape.Textures.Count > 0 && childShape.TextureSizes.Count == 0) - always copy over "model wide" default size to texture specific size when not specified otherwise we take on weird texture sizes
                {
                    foreach (var val in childShape.Textures)
                    {
                        if (TextureSizes.ContainsKey(val.Key)) continue;

                        TextureSizes[val.Key] = new int[] { childShape.TextureWidth, childShape.TextureHeight };
                    }
                }
            }

            return anyElementAdded;
        }

        private AnimationKeyFrame getOrCreateKeyFrame(Animation entityAnim, int frame)
        {
            for (int ei = 0; ei < entityAnim.KeyFrames.Length; ei++)
            {
                var entityKeyFrame = entityAnim.KeyFrames[ei];
                if (entityKeyFrame.Frame == frame)
                {
                    return entityKeyFrame;
                }
            }

            for (int ei = 0; ei < entityAnim.KeyFrames.Length; ei++)
            {
                var entityKeyFrame = entityAnim.KeyFrames[ei];
                if (entityKeyFrame.Frame > frame)
                {
                    var kfm = new AnimationKeyFrame() { Frame = frame, Elements = new Dictionary<string, AnimationKeyFrameElement>() };
                    entityAnim.KeyFrames = entityAnim.KeyFrames.InsertAt(kfm, ei);
                    return kfm;
                }
            }

            var kf = new AnimationKeyFrame() { Frame = frame, Elements = new Dictionary<string, AnimationKeyFrameElement>() };
            entityAnim.KeyFrames = entityAnim.KeyFrames.InsertAt(kf, 0);
            return kf;
        }


        /// <summary>
        /// Collects all the elements in the shape recursively.
        /// </summary>
        /// <param name="elements"></param>
        /// <param name="elementsByName"></param>
        /// <param name="attachPointCodesForDuplicateCheck"></param>
        /// <param name="errorLogger"></param>
        /// <param name="shapeName"></param>
        public void CollectElements(ShapeElement[] elements, IDictionary<string, ShapeElement> elementsByName, HashSet<string> attachPointCodesForDuplicateCheck, ILogger errorLogger, string shapeName)
        {
            if (elements == null) return;

            for (int i = 0; i < elements.Length; i++)
            {
                ShapeElement elem = elements[i];

                elementsByName[elem.Name] = elem;

                if (elem.AttachmentPoints != null)
                {
                    foreach (var ap in elem.AttachmentPoints)
                    {
                        if (attachPointCodesForDuplicateCheck.Contains(ap.Code))
                        {
                            errorLogger.Warning("Shape file {0}: Found duplicated attachment point code '{1}' (attached to element {2}), this will result in undefined behavior. Ensure a unique code for each AP.", shapeName, ap.Code, elem.Name);
                        }
                        else
                        {
                            attachPointCodesForDuplicateCheck.Add(ap.Code);
                        }
                    }
                }

                CollectElements(elem.Children, elementsByName, attachPointCodesForDuplicateCheck, errorLogger, shapeName);
            }
        }


        /// <summary>
        /// Resolves all joints and loads them.
        /// </summary>
        /// <param name="shapeName"></param>
        /// <param name="requireJointsForElements"></param>
        /// <param name="errorLogger"></param>
        public void ResolveAndFindJoints(ILogger errorLogger, string shapeName, params string[] requireJointsForElements)
        {
            ResolveAndFindJoints(errorLogger, shapeName, null, requireJointsForElements);
        }

        public void ResolveAndFindJoints(ILogger errorLogger, string shapeName, Dictionary<string, ShapeElement> elementsByName, params string[] requireJointsForElements)
        {
            var Animations = this.Animations;
            if (Animations == null) return;

            if (elementsByName == null)
            {
                elementsByName = new Dictionary<string, ShapeElement>(Elements.Length);
                CollectElements(Elements, elementsByName, new HashSet<string>(), errorLogger, shapeName);
            }

            int jointCount = 0;

            HashSet<string> AnimatedElements = new HashSet<string>();

            HashSet<string> animationCodes = new HashSet<string>();

            int version = -1;
            bool errorLogged = false;

            for (int i = 0; i < Animations.Length; i++)
            {
                Animation anim = Animations[i];

                if (!animationCodes.Add(anim.Code))
                {
                    errorLogger?.Warning("Shape {0}: Two or more animations use the same code '{1}'. This will lead to undefined behavior.", shapeName, anim.Code);
                }

                if (version == -1) version = anim.Version;
                else if (version != anim.Version)
                {
                    if (!errorLogged) errorLogger?.Error("Shape {0} has mixed animation versions. This will cause incorrect animation blending.", shapeName);
                    errorLogged = true;
                }

                var KeyFrames = anim.KeyFrames;
                for (int j = 0; j < KeyFrames.Length; j++)
                {
                    AnimationKeyFrame kf = KeyFrames[j];
                    foreach (var key in kf.Elements.Keys) AnimatedElements.Add(key);
                    kf.Resolve(elementsByName);
                }
            }

            foreach (ShapeElement elem in elementsByName.Values)
            {
                elem.JointId = 0;
            }

            int maxDepth = 0;

            foreach (string code in AnimatedElements)
            {
                elementsByName.TryGetValue(code, out ShapeElement elem);
                if (elem == null) continue;
                AnimationJoint joint = new AnimationJoint() { JointId = ++jointCount, Element = elem };
                JointsById[jointCount] = joint;

                maxDepth = Math.Max(maxDepth, elem.CountParents());
            }

            // Currently used to require a joint for the head for head control, but not really used because
            // the player head also happens to be using in animations so it has a joint anyway
            foreach (string elemName in requireJointsForElements)
            {
                if (!AnimatedElements.Contains(elemName))
                {
                    ShapeElement elem = GetElementByName(elemName);
                    if (elem == null) continue;

                    AnimationJoint joint = new AnimationJoint() { JointId = ++jointCount, Element = elem };
                    JointsById[joint.JointId] = joint;
                    maxDepth = Math.Max(maxDepth, elem.CountParents());
                }
            }



            // Iteratively and recursively assign the lowest depth to highest depth joints to all elements
            // prevents that we overwrite a child joint id with a parent joint id
            for (int depth = 0; depth <= maxDepth; depth++)
            {
                foreach (AnimationJoint joint in JointsById.Values)
                {
                    if (joint.Element.CountParents() != depth) continue;

                    joint.Element.SetJointId(joint.JointId);
                }
            }
        }

        /// <summary>
        /// Tries to load the shape from the specified JSON file, with error logging
        /// <br/>Returns null if the file could not be found, or if there was an error
        /// </summary>
        /// <param name="api"></param>
        /// <param name="shapePath"></param>
        /// <returns></returns>
        public static Shape TryGet(ICoreAPI api, string shapePath)
        {
            ShapeElement.locationForLogging = shapePath;
            try
            {
                return api.Assets.TryGet(shapePath)?.ToObject<Shape>();
            }
            catch (Exception e)
            {
                api.World.Logger.Error("Exception thrown when trying to load shape file {0}", shapePath);
                api.World.Logger.Error(e);
                return null;
            }
        }

        /// <summary>
        /// Tries to load the shape from the specified JSON file, with error logging
        /// <br/>Returns null if the file could not be found, or if there was an error
        /// </summary>
        /// <param name="api"></param>
        /// <param name="shapePath"></param>
        /// <returns></returns>
        public static Shape TryGet(ICoreAPI api, AssetLocation shapePath)
        {
            ShapeElement.locationForLogging = shapePath;
            try
            {
                return api.Assets.TryGet(shapePath)?.ToObject<Shape>();
            }
            catch (Exception e)
            {
                api.World.Logger.Error("Exception thrown when trying to load shape file {0}\n{1}", shapePath, e.Message);
                return null;
            }
        }

        public static Shape TryGetFast(ICoreAPI api, AssetLocation shapePath)
        {
            ShapeElement.locationForLogging = shapePath;
            try
            {
                return api.Assets.TryGet(shapePath)?.ToObjectFast<Shape>(shapePath.Domain);
            }
            catch (Exception e)
            {
                api.World.Logger.Error("Exception thrown when trying to load shape file {0}\n{1}", shapePath, e.Message);
                return null;
            }
        }

        public void WalkElements(string wildcardpath, Action<ShapeElement> onElement)
        {
            walkElements(Elements, wildcardpath, onElement);
        }

        private void walkElements(ShapeElement[] elements, string wildcardpath, Action<ShapeElement> onElement)
        {
            if (elements == null) return;

            string pathElem;
            string subPath;

            int slashIndex = wildcardpath.IndexOf('/');
            if (slashIndex >= 0) {
                pathElem = wildcardpath.Substring(0, slashIndex);
                subPath = wildcardpath.Substring(slashIndex + 1);
            } else
            {
                pathElem = wildcardpath;
                subPath = "";
                if (pathElem == "*") subPath = "*";
            }

            foreach (ShapeElement elem in elements)
            {
                if (pathElem == "*" || elem.Name.Equals(pathElem, StringComparison.InvariantCultureIgnoreCase))
                {
                    onElement(elem);
                    if (elem.Children != null)
                    {
                        walkElements(elem.Children, subPath, onElement);
                    }
                }
            }
        }


        public ShapeElement FindElement(string wildcard, StringComparison stringComparison = StringComparison.OrdinalIgnoreCase)
        {
            if (Elements == null) return null;

            return GetElementByName(wildcard, Elements, true);
        }



        /// <summary>
        /// Recursively searches the element by name from the shape.
        /// </summary>
        /// <param name="name">The name of the element to get.</param>
        /// <param name="stringComparison">Ignored but retained for API backwards compatibility. The implementation always uses OrdinalIgnoreCase comparison</param>
        /// <returns>The shape element or null if none was found</returns>
        public ShapeElement GetElementByName(string name, StringComparison stringComparison = StringComparison.OrdinalIgnoreCase)
        {
            if (Elements == null) return null;

            return GetElementByName(name, Elements, false);
        }

        ShapeElement GetElementByName(string name, ShapeElement[] elems, bool isWildcard)
        {
            foreach (ShapeElement elem in elems)
            {
                if (isWildcard ? WildcardUtil.Match(name, elem.Name) : elem.Name.EqualsFastIgnoreCase(name)) return elem;
                if (elem.Children != null)
                {
                    ShapeElement foundElem = GetElementByName(name, elem.Children, isWildcard);
                    if (foundElem != null) return foundElem;
                }
            }

            return null;
        }

        public void RemoveElements(string[] elementNames)
        {
            if (elementNames == null) return;

            foreach (var val in elementNames)
            {
                RemoveElementByName(val);
                RemoveElementByName("skinpart-" + val);
            }

        }

        /// <summary>
        /// Also checks for atachment points being removed
        /// </summary>
        public void RemoveElements(string[] elementNames, string shapePathForLogging, ICoreAPI api)
        {
            if (elementNames == null) return;

            if (shapePathForLogging != null && api != null && Elements != null)
            {
                foreach (ShapeElement element in Elements)
                {
                    CheckForAttachmentPointsBeingRemovedRecrusive(element, elementNames, shapePathForLogging, api);
                }
            }

            foreach (var val in elementNames)
            {
                RemoveElementByName(val);
                RemoveElementByName("skinpart-" + val);
            }
        }

        public static void CheckForAttachmentPointsBeingRemovedRecrusive(ShapeElement element, string[] willDeleteElements, string shapePathForLogging, ICoreAPI api)
        {
            if (willDeleteElements == null || element == null || shapePathForLogging == null || api == null) return;

            if (element.AttachmentPoints != null && element.AttachmentPoints.Length > 0)
            {
                bool matches = false;
                foreach (string elementToDelete in willDeleteElements)
                {
                    if (elementToDelete != null && element.Name != null && Shape.MatchElementWithoutPrefix(elementToDelete, element.Name))
                    {
                        matches = true;
                        break;
                    }
                }

                if (matches)
                {
                    IEnumerable<string> affectedPoints = element.AttachmentPoints.Select(point => point.Code ?? "");
                    if (affectedPoints.Any())
                    {
                        string affectedPointsList = affectedPoints.Aggregate((a, b) => $"{a}, {b}");
                        api.Logger.Warning($"Shape element '{element.Name}' containing attachment points '{affectedPointsList}' being deleted from shape '{shapePathForLogging}' which can result in bugs.");
                        return;
                    }
                }
            }

            if (element.Children != null)
            {
                foreach (ShapeElement childElement in element.Children)
                {
                    if (childElement == null) continue;

                    CheckForAttachmentPointsBeingRemovedRecrusive(childElement, willDeleteElements, shapePathForLogging, api);
                }
            }
        }



        /// <summary>
        /// Removes *all* elements with given name
        /// </summary>
        /// <param name="name"></param>
        /// <param name="stringComparison"></param>
        /// <returns></returns>
        public bool RemoveElementByName(string name, StringComparison stringComparison = StringComparison.InvariantCultureIgnoreCase)
        {
            return RemoveElementByName(name, ref Elements, stringComparison);
        }

        public const char RemoveElementPrefixDelimeter = '@';

        bool RemoveElementByName(string name, ref ShapeElement[] elems, StringComparison stringComparison = StringComparison.InvariantCultureIgnoreCase)
        {
            if (elems == null) return false;

            bool removed=false;

            for (int i = 0; i < elems.Length; i++)
            {
                if (MatchElementWithoutPrefix(name, elems[i].Name, stringComparison))
                {
                    RememberRemovedElements(elems[i]);
                    elems = elems.RemoveAt(i);
                    removed = true;
                    i--;
                    continue;
                }

                if (RemoveElementByName(name, ref elems[i].Children, stringComparison))
                {
                    removed = true;
                }
            }

            return removed;
        }

        public static bool MatchElementWithoutPrefix(string pattern, string elementName, StringComparison comparison = StringComparison.InvariantCultureIgnoreCase)
        {
            int delimeterIndex = elementName.IndexOf(RemoveElementPrefixDelimeter);
            ReadOnlySpan<char> part = delimeterIndex >= 0 ? elementName.AsSpan(delimeterIndex + 1) : elementName.AsSpan();
            return part.Equals(pattern.AsSpan(), comparison);
        }

        private void RememberRemovedElements(ShapeElement element)
        {
            removedElementNames ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            removedElementNames.Add(element.Name);

            if (element.Children != null)
            {
                foreach (var child in element.Children)
                {
                    RememberRemovedElements(child);
                }
            }
        }

        public ShapeElement[] CloneElements()
        {
            if (Elements == null) return null;

            ShapeElement[] elems = new ShapeElement[Elements.Length];

            for (int i = 0; i < elems.Length; i++)
            {
                elems[i] = Elements[i].Clone();
            }

            return elems;
        }

        public Animation[] CloneAnimations()
        {
            var Animations = this.Animations;   // local variable of the same thing for performance, this helps with arrays because the JIT then knows the array ref cannot change
            if (Animations == null) return null;

            Animation[] elems = new Animation[Animations.Length];

            for (int i = 0; i < Animations.Length; i++)
            {
                elems[i] = Animations[i].Clone();
            }

            return elems;
        }

        public void CacheInvTransforms() => CacheInvTransforms(Elements);

        public static void CacheInvTransforms(ShapeElement[] elements)
        {
            if (elements == null) return;

            for (int i = 0; i < elements.Length; i++)
            {
                elements[i].CacheInverseTransformMatrix();
                CacheInvTransforms(elements[i].Children);
            }
        }


        /// <summary>
        /// Creates a copy of the shape deep enough for most operations. It does not clone element Faces or keyframe elements. 
        /// If the shape has animations, then it also resolves references and joints to ensure the cloned shape is fully initialized
        /// </summary>
        /// <returns></returns>
        public Shape Clone()
        {
            var shape = new Shape()
            {
                Elements = CloneElements(),
                Animations = CloneAnimations(),
                TextureWidth = TextureWidth,
                TextureHeight = TextureHeight,
                TextureSizes = TextureSizes,
                Textures = Textures,
                removedElementNames = removedElementNames == null ? null : new HashSet<string>(removedElementNames, StringComparer.OrdinalIgnoreCase),
            };

            for (int i = 0; i < shape.Elements.Length; i++)
            {
                shape.Elements[i].ResolveReferences();
            }

            return shape;
        }

        /// <summary>
        /// Creates an almost full depth clone of the shape file. JointsById and AnimationsByCrc32 are not cloned but left empty.
        /// </summary>
        /// <returns></returns>
        public Shape DeepClone()
        {
            var shape = new Shape
            {
                Elements = CloneElements(),
                Animations = CloneAnimations(),
                TextureWidth = TextureWidth,
                TextureHeight = TextureHeight,
                Textures = Textures?.ToDictionary(entry => entry.Key, entry => entry.Value?.Clone()),
                TextureSizes = TextureSizes?.ToDictionary(entry => entry.Key, entry => (int[])entry.Value?.Clone())
            };

            // CloneAnimations() copies keyframe dictionaries but shares their element values.
            if (shape.Animations != null)
            {
                foreach (var animation in shape.Animations)
                {
                    foreach (var frame in animation.KeyFrames)
                    {
                        if (frame.Elements != null)
                        {
                            foreach (var entry in frame.Elements)
                            {
                                frame.Elements[entry.Key] = entry.Value.Clone();
                            }
                        }
                    }
                }
            }

            foreach (var root in shape.Elements)
            {
                root.WalkRecursive(element =>
                {
                    if (element.FacesResolved != null)
                    {
                        for (int i = 0; i < element.FacesResolved.Length; i++)
                        {
                            var face = element.FacesResolved[i];
                            if (face == null) continue;
                            element.FacesResolved[i] = new ShapeElementFace
                            {
                                Texture = face.Texture,
                                Uv = (float[])face.Uv?.Clone(),
                                ReflectiveMode = face.ReflectiveMode,
                                WindMode = (sbyte[])face.WindMode?.Clone(),
                                WindData = (sbyte[])face.WindData?.Clone(),
                                Rotation = face.Rotation,
                                Glow = face.Glow,
                                Enabled = face.Enabled
                            };
                        }
                    }

                    if (element.AttachmentPoints != null)
                    {
                        for (int i = 0; i < element.AttachmentPoints.Length; i++)
                        {
                            var point = element.AttachmentPoints[i];
                            element.AttachmentPoints[i] = new AttachmentPoint
                            {
                                ParentElement = element,
                                Code = point.Code,
                                PosX = point.PosX,
                                PosY = point.PosY,
                                PosZ = point.PosZ,
                                RotationX = point.RotationX,
                                RotationY = point.RotationY,
                                RotationZ = point.RotationZ
                            };
                        }
                    }
                });
            }

            return shape;
        }



        public void InitForAnimations(ILogger logger, string shapeNameForLogging, params string[] requireJointsForElements)
        {
            InitForAnimations(logger, shapeNameForLogging, null, requireJointsForElements);
        }

        public void InitForAnimations(ILogger logger, string shapeNameForLogging, string[] disableElements, params string[] requireJointsForElements)
        {
            if (JointsById.Count > 0) return;     // For animated shapes (with joints) ensure we only resolve joints once per shape, because otherwise some faces stop animating properly (GitHub #6144)
                                                  // - should work even if different entity codes (e.g. male/female deer) share the same shape instance

            CacheInvTransforms();
            Dictionary<string, ShapeElement> elementsByName = CollectAndResolveReferences(logger, shapeNameForLogging, disableElements);

            lock (JointsById)               // Robust, in case of race condition between this method in different threads
            {
                if (JointsById.Count > 0) return;     // Second check, in case of race conditions
                ResolveAndFindJoints(logger, shapeNameForLogging, elementsByName, requireJointsForElements);
            }
        }

        private void ResolveReferences(ILogger errorLogger, string shapeName, Dictionary<string, ShapeElement> elementsByName, AnimationKeyFrame keyFrame, string[] disableElements)
        {
            if (keyFrame?.Elements == null) return;

            foreach ((string elementName, AnimationKeyFrameElement keyFrameElement) in keyFrame.Elements)
            {
                if (elementsByName.TryGetValue(elementName, out ShapeElement shapeElement))
                {
                    keyFrameElement.ForElement = shapeElement;
                }
                else if (disableElements != null && !disableElements.Any(disabledElement => MatchElementWithoutPrefix(disabledElement, elementName)))
                {
                    errorLogger.Warning($"Shape {shapeName} has a key frame element for which the referencing shape element '{elementName}' cannot be found.");

                    keyFrameElement.ForElement = new ShapeElement();
                }
            }
        }

        public virtual void FreeRAMServer()
        {
            Textures = null;

            if (Elements != null)
            {
                foreach (var elem in Elements)   // Elements are still required on the server for AnimationManager reasons
                {
                    elem.FreeRAMServer();
                }
            }

            var Animations = this.Animations;
            if (Animations != null)
            {
                for (int i = 0; i < Animations.Length; i++)
                {
                    var anim = Animations[i];
                    anim.Code = anim.Code.DeDuplicate();
                    anim.Name = anim.Name.DeDuplicate();

                    var KeyFrames = anim.KeyFrames;
                    for (int j = 0; j < KeyFrames.Length; j++)
                    {
                        var Elements = KeyFrames[j].Elements;
                        if (Elements == null) continue;

                        var newElements = new Dictionary<string, AnimationKeyFrameElement>(Elements.Count);
                        foreach (var entry in Elements)
                        {
                            newElements[entry.Key.DeDuplicate()] = entry.Value;
                            entry.Value.ForElement.Name = entry.Value.ForElement.Name.DeDuplicate();
                        }
                        KeyFrames[j].Elements = newElements;
                    }
                }
            }
        }

        
    }
}
