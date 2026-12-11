using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.Contact.Components;
using VRC.SDKBase;
using Wirenook.Assets;
using Wirenook.Assets.Editor;
using Wirenook.WorldSync.Editor;

namespace Wirenook.PartyTricks.Editor
{
    public static partial class PartyTricksBuild
    {
        public const string HammerPrefab = Prefabs + "/Wirenook Bonk Hammer.prefab";
        public const string VanishPrefab = Prefabs + "/Wirenook Vanishing Act.prefab";
        public const string BusyPrefab = Prefabs + "/Wirenook Busy Sign.prefab";
        public const string BundlePrefab = Prefabs + "/Wirenook Party Tricks.prefab";

        /// <summary>The synced switch of the vanishing act; see <see cref="Vanish"/>.</summary>
        public const string VanishParameter = "WN/Vanish";

        /// <summary>
        /// A toy mallet for the right hand that goes BONK when its head lands
        /// on someone's head or body, with a burst of stars at the face.
        ///
        /// The wearer's client is the one that notices a hit: a contact on
        /// the mallet's head that fires when another avatar's standard head
        /// or torso contact enters it at speed. It then raises one synced bit
        /// for a quarter of a second, and everyone plays the bonk from that
        /// bit, so nobody hears a hit the wearer did not land, or misses one
        /// that they did.
        /// </summary>
        public static void Hammer()
        {
            const string parameter = "WN/Hammer";
            const string hit = "WN/HammerHit";
            const string bonk = "WN/Bonk";

            FeaturePrefab.Edit(HammerPrefab, root =>
            {
                var mount = FeaturePrefab.Child(root, "Mount");
                FeaturePrefab.AttachToBone(mount, HumanBodyBones.RightHand);
                var grip = FeaturePrefab.Child(mount, "Grip");
                var fit = FeaturePrefab.Ensure<WirenookHandGrip>(grip);
                fit.hand = HumanBodyBones.RightHand;
                // The handle lies across the palm rather than a little way
                // out along the fingers.
                fit.alongFingers = 0.05f;
                // A fist round a thin handle.
                fit.held = new List<WirenookHeldWhen> { WirenookHeldWhen.On(parameter) };
                fit.curl = 0.8f;
                fit.indexCurl = 0.8f;
                fit.thumbCurl = 0.85f;

                // A grip points a tool where the fingers point, with its top
                // to the back of the hand. A hammer's handle runs out of the
                // thumb side of the fist instead, so it is laid over on its
                // side; the head still strikes the way the fingers point.
                var hold = FeaturePrefab.Child(grip, "Hold");
                hold.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                var model = FeaturePrefab.Model(hold, Models + "/hammer.fbx");
                var body = FeaturePrefab.Bone(model, "Hammer");
                var impact = FeaturePrefab.Bone(model, "Hammer.Impact");
                var bodyPath = FeaturePrefab.PathTo(root, body);
                var impactPath = FeaturePrefab.PathTo(root, impact);

                // The mallet's head, in the model's own space.
                var strike = FeaturePrefab.Child(body.gameObject, "Strike");
                strike.transform.position = model.transform.TransformPoint(new Vector3(0f, 0.36f, 0f));
                var receiver = FeaturePrefab.Ensure<VRCContactReceiver>(strike);
                receiver.shapeType = ContactBase.ShapeType.Sphere;
                receiver.radius = 0.11f;
                // Only the wearer's client keeps score.
                receiver.localOnly = true;
                receiver.allowSelf = true;
                receiver.allowOthers = true;
                // VRChat gives every avatar contacts with these tags.
                receiver.collisionTags = new List<string> { "Head", "Torso" };
                receiver.receiverType = ContactReceiver.ReceiverType.OnEnter;
                // Resting the mallet on someone is not a bonk.
                receiver.minVelocity = 0.6f;
                receiver.parameter = hit;

                WirenookSounds.Source(root);

                var fx = ControllerBuilder.Rebuild(Generated + "/hammer-fx.controller");
                // The stars stay folded away whatever the mallet is doing; the
                // layer below unfolds them for a hit.
                PopToggle.Layer(fx, "Hammer", parameter, bodyPath, (clip, phase) =>
                    PopToggle.Scale(clip, impactPath, AnimationCurve.Constant(0f, 1f / 60f, 0f)));

                fx.Bool(bonk).Bool(hit).Bool("IsLocal");
                var burst = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.06f, 1.25f), new Keyframe(0.3f, 0f));
                for (var key = 0; key < burst.length; key++) burst.SmoothTangents(key, 0f);
                AnimationClip Stars(string name, AnimationCurve scale) =>
                    fx.Clip("bonk " + name, clip => PopToggle.Scale(clip, impactPath, scale));

                var layer = fx.Layer("Bonk");
                var idle = layer.State("Idle", Stars("idle", AnimationCurve.Constant(0f, 1f / 60f, 0f)));
                var landed = layer.State("Landed", Stars("landed", burst));
                var spent = layer.State("Spent", Stars("spent", AnimationCurve.Constant(0f, 1f / 60f, 0f)));
                WirenookSounds.PlayOnEnter(landed, WirenookSounds.SourceName, "bonk");
                idle.To(landed).IfTrue(bonk);
                landed.To(spent).AfterTime(1f);
                // Waits for the bit to drop, so one hit is one bonk.
                spent.To(idle).IfFalse(bonk);

                var watch = fx.Layer("Bonk Watch");
                var ready = watch.State("Ready");
                var raise = watch.State("Raise", fx.Clip("bonk raise", clip => clip.Hold(0.25f)));
                var lower = watch.State("Lower", fx.Clip("bonk lower", clip => clip.Hold(0.2f)));
                raise.Behaviour<VRCAvatarParameterDriver>(driver => SetLocally(driver, bonk, 1f));
                lower.Behaviour<VRCAvatarParameterDriver>(driver => SetLocally(driver, bonk, 0f));
                ready.To(raise).IfTrue("IsLocal").IfTrue(parameter).IfTrue(hit);
                raise.To(lower).AfterTime(1f);
                lower.To(ready).AfterTime(1f);
                fx.Save();

                FeaturePrefab.Merge(root, fx.Controller);
                FeaturePrefab.Parameters(root, FeaturePrefab.SyncedBool(parameter), FeaturePrefab.SyncedBool(bonk), Unsynced(hit));
                FeaturePrefab.InstallMenu(root);
                FeaturePrefab.MenuToggle(root, "Bonk Hammer", "hammer", parameter);
                FeaturePrefab.Describe(root, "bonk-hammer", "Bonk hammer", "hammer", "bonk hammer", 30, joinAvatarMesh: true);
            });
        }

        /// <summary>
        /// The substitution trick: the wearer goes up in a puff of smoke and
        /// a log is left standing where they were. They stay hidden, free to
        /// walk off, until the switch goes off again, when they come back in
        /// another puff wherever they have got to and the log goes.
        ///
        /// The log's place is synced, so people who arrive during the trick
        /// see it where it was left.
        ///
        /// The trick does not hide the wearer itself. Its "Vanish Body" layer
        /// says that they have vanished (<see cref="WirenookSignals.Vanished"/>),
        /// on every client for itself and once the smoke is thick enough to
        /// cover the change, and the layer that draws the figure hides it:
        /// the invisible switch's, of net.wirenook.adventure-tools, which
        /// the avatar has to carry (the build stops if nothing listens).
        /// Nobody else is shown the wearer then, whatever they wear or hold;
        /// they see themself as mist, which is how they know that it has
        /// worked. It was a scale on the hips bone once, which a humanoid's
        /// animator never applies: the smoke and the log came and the wearer
        /// stood there.
        ///
        /// There are two puffs, and where each is matters:
        ///
        ///   going   where the wearer was. It is part of the log's own mesh
        ///           (<see cref="SmokeInTheLog"/>), so it stays at the log
        ///           when they walk off, is drawn although they no longer
        ///           are, and costs no renderer or material of its own.
        ///   coming  where the wearer is now. It is part of the avatar's
        ///           mesh, as it always was, and so is only drawn once the
        ///           figure is: they are shown again in the instant it
        ///           starts, and it starts thick.
        ///
        /// The log stands apart from the figure, like everything set down
        /// through a synced anchor.
        /// </summary>
        public static void Vanish()
        {
            // How long the smoke by the log takes to cover whoever stood there.
            const float coverSeconds = 0.12f;

            SyncedAnchor.Prepare();
            FeaturePrefab.Edit(VanishPrefab, root =>
            {
                // Dropped at the wearer's feet, facing the way they faced.
                var carry = FeaturePrefab.Child(root, "Carry");
                var standIn = FeaturePrefab.Child(root, "Stand In");
                var rig = SyncedAnchor.Configure(root, standIn, carry.transform, VanishParameter);
                var log = FeaturePrefab.Find(RigidProp.Build(standIn, Models + "/log.fbx", Generated), "Log");
                var logPath = FeaturePrefab.PathTo(root, log);
                SmokeInTheLog(log);

                var smoke = FeaturePrefab.Model(FeaturePrefab.Child(root, "Smoke"), Models + "/puff.fbx");
                var smokePath = FeaturePrefab.PathTo(root, FeaturePrefab.Bone(smoke, "Puff"));
                WirenookSounds.Source(root);

                // What an earlier build hid the wearer with.
                var stale = root.transform.Find("Hide Body");
                if (stale != null) Object.DestroyImmediate(stale.gameObject);

                var fx = ControllerBuilder.Rebuild(Generated + "/vanish-fx.controller");
                rig.DropLayers(fx, "Vanish Log", VanishParameter, logPath);

                AnimationCurve Eased(params (float time, float size)[] keys)
                {
                    var curve = new AnimationCurve(keys.Select(key => new Keyframe(key.time, key.size)).ToArray());
                    for (var key = 0; key < curve.length; key++) curve.SmoothTangents(key, 0f);
                    return curve;
                }

                var clear = AnimationCurve.Constant(0f, 1f / 60f, 0f);
                // Up fast, hang, and thin away to nothing.
                var billow = Eased((0f, 0.3f), (0.1f, 1.15f), (0.38f, 1.4f), (0.65f, 0f));
                // The puff by the log is scaled by the log as well, which is popping
                // in under it for the first quarter of a second. What the material is
                // told is what that leaves to say, so that between them it billows as
                // above; in the first frames, when the log is next to nothing, as near
                // as a sane number comes.
                var pop = PopToggle.Overshoot(0f, 1f, PopToggle.AppearSeconds);
                float Said(float time) =>
                    Mathf.Min(billow.Evaluate(time) / (time < PopToggle.AppearSeconds ? Mathf.Max(pop.Evaluate(time), 0.05f) : 1f), 3f);
                var going = Eased(new[] { 0f, 0.04f, 0.07f, 0.1f, 0.14f, 0.17f, 0.22f, 0.28f, 0.38f, 0.5f, 0.65f }
                    .Select(time => (time, Said(Mathf.Max(time, 0.04f)))).ToArray());
                // And the one the wearer comes back in is there at once: there is no figure to cover until it is.
                var coming = Eased((0f, 1f), (0.07f, 1.3f), (0.3f, 1.4f), (0.6f, 0f));
                AnimationClip Smoke(string name, AnimationCurve byTheLog, AnimationCurve byTheWearer) =>
                    fx.Clip("vanish smoke " + name, clip =>
                    {
                        OnePieceProp.Show(clip, logPath, SmokePart, byTheLog);
                        PopToggle.Scale(clip, smokePath, byTheWearer);
                    });

                var layer = fx.Layer("Vanish Smoke");
                var here = layer.State("Here", Smoke("here", clear, clear));
                var leaving = layer.State("Going", Smoke("going", going, clear));
                var gone = layer.State("Gone", Smoke("gone", clear, clear));
                var returning = layer.State("Coming", Smoke("coming", clear, coming));
                WirenookSounds.PlayOnEnter(leaving, WirenookSounds.SourceName, "poof");
                WirenookSounds.PlayOnEnter(returning, WirenookSounds.SourceName, "poof");
                here.To(leaving).IfTrue(VanishParameter);
                leaving.To(gone).AfterTime(1f);
                gone.To(returning).IfFalse(VanishParameter);
                returning.To(here).AfterTime(1f);

                // Says that the wearer has vanished; what draws the figure does the rest.
                fx.Float(WirenookSignals.Vanished);
                AnimationClip Body(string name, bool vanished, float seconds = 1f / 60f) => fx.Clip("vanish body " + name,
                    clip => clip.Parameter(WirenookSignals.Vanished, AnimationCurve.Constant(0f, seconds, vanished ? 1f : 0f)));
                var body = fx.Layer(VanishBodyLayer);
                var shown = body.State("Shown", Body("shown", false));
                // Waits until the smoke is thick enough to hide the change.
                var covering = body.State("Covering", Body("covering", false, coverSeconds));
                var hidden = body.State("Hidden", Body("hidden", true));
                shown.To(covering).IfTrue(VanishParameter);
                covering.To(hidden).AfterTime(1f);
                // And back at once: the smoke they come back in is drawn with them.
                hidden.To(shown).IfFalse(VanishParameter);
                fx.Save();

                FeaturePrefab.Merge(root, fx.Controller);

                FeaturePrefab.Parameters(root, rig.Parameters()
                    .Prepend(Unsynced(WirenookSignals.Vanished)).Prepend(FeaturePrefab.SyncedBool(VanishParameter)).ToArray());
                FeaturePrefab.InstallMenu(root);
                FeaturePrefab.MenuToggle(root, "Vanish", "vanish", VanishParameter);
                FeaturePrefab.Describe(root, "vanishing-act", "Vanishing act", "vanish", "vanish", 45, joinAvatarMesh: true);
            });

            // The controller an earlier build reached into the avatar with, for the hips.
            AssetDatabase.DeleteAsset(Generated + "/vanish-hide-fx.controller");
        }

        /// <summary>The layer of the vanishing act that says the wearer has vanished; a build that has it has the act.</summary>
        public const string VanishBodyLayer = "Vanish Body";

        /// <summary>Which part of the log's mesh the smoke is (<see cref="OnePieceProp.Show"/>).</summary>
        private const int SmokePart = 0;

        /// <summary>
        /// Folds the puff of smoke into the log's mesh as a part of it, which
        /// the material grows from a point and shrinks back to
        /// (<see cref="OnePieceProp"/> does the same for one model; these
        /// are two). The log is a renderer of its own already, standing in
        /// the world; smoke that is to stay where the wearer was, and be
        /// drawn while they are not, has to be on it, and as another mesh it
        /// would be another renderer and another material slot.
        ///
        /// Both are modelled standing on the same spot, so the puff rises
        /// round the log from the ground it stands on. On Android and iOS,
        /// where no shader knows the trick, the part stays folded away and
        /// the log comes without smoke.
        /// </summary>
        private static void SmokeInTheLog(Transform log)
        {
            const string modelPath = Models + "/puff.fbx";
            var filter = log.GetComponent<MeshFilter>();
            var renderer = log.GetComponent<MeshRenderer>();
            var alone = filter.sharedMesh;

            var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            if (model == null) throw new System.IO.FileNotFoundException("Export the model from Blender first.", modelPath);
            var skin = model.GetComponentInChildren<SkinnedMeshRenderer>(true);
            var puff = skin.sharedMesh;
            var bone = System.Array.FindIndex(skin.bones, candidate => candidate.name == "Puff");
            if (bone < 0) throw new System.IO.InvalidDataException(modelPath + " has no bone named Puff.");
            if (puff.boneWeights.Any(weight => weight.boneIndex0 != bone || weight.weight0 < 0.999f))
                throw new System.IO.InvalidDataException(modelPath + ": every vertex has to be bound to the Puff bone alone.");
            if (renderer.sharedMaterials.Length != 1 || skin.sharedMaterials.Length != 1 || renderer.sharedMaterials[0] != skin.sharedMaterials[0])
                throw new System.IO.InvalidDataException("The log and the puff of smoke have to share one material to share one mesh.");

            // Out of the puff's mesh into its model, and from there into the log's own space: the
            // log's object stands under its container as its bone stands in its model.
            var boneInModel = model.transform.worldToLocalMatrix * skin.bones[bone].localToWorldMatrix;
            var modelInLog = Matrix4x4.TRS(log.localPosition, log.localRotation, log.localScale).inverse;
            var place = modelInLog * boneInModel * puff.bindposes[bone];
            var point = (modelInLog * boneInModel).MultiplyPoint3x4(Vector3.zero);

            var vertices = alone.vertices.ToList();
            var normals = alone.normals.ToList();
            var uvs = alone.uv.ToList();
            var places = Enumerable.Repeat(Vector2.zero, vertices.Count).ToList();
            var which = Enumerable.Repeat(Vector2.zero, vertices.Count).ToList();
            var bounds = alone.bounds;
            var first = vertices.Count;
            var puffVertices = puff.vertices;
            var puffNormals = puff.normals;
            var puffUvs = puff.uv;
            for (var vertex = 0; vertex < puffVertices.Length; vertex++)
            {
                var offset = place.MultiplyPoint3x4(puffVertices[vertex]) - point;
                // As large as it is ever drawn.
                bounds.Encapsulate(point + offset * 1.5f);
                vertices.Add(point);
                normals.Add(place.MultiplyVector(puffNormals[vertex]).normalized);
                uvs.Add(puffUvs[vertex]);
                places.Add(new Vector2(offset.x, offset.y));
                // Negative, both, as OnePieceProp stores them: no mesh that merely lacks these sets is ever handed that.
                which.Add(new Vector2(-(SmokePart + 1), -(offset.z + 16f)));
            }

            var mesh = AssetFolders.LoadOrCreate(Generated + "/log with smoke.asset", () => new Mesh());
            mesh.Clear();
            mesh.name = "log with smoke";
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetUVs(ToonMaterial.ScreenUvChannel, places);
            mesh.SetUVs(ToonMaterial.ScreenUvChannel + 1, which);
            mesh.SetTriangles(alone.triangles.Concat(puff.triangles.Select(corner => corner + first)).ToArray(), 0);
            // The folded smoke is not where it will be drawn; the bounds have to cover it unfolded.
            mesh.bounds = bounds;
            EditorUtility.SetDirty(mesh);
            filter.sharedMesh = mesh;
        }

        /// <summary>
        /// A little window that hovers by the wearer's head while they are
        /// looking at something nobody else can see: a desktop overlay, a
        /// menu, a message. It is one synced switch, <c>WN/Busy</c>, in the
        /// menu and open to OSC, so a program that knows when an overlay is
        /// up can set it; VRChat itself does not tell an avatar.
        /// </summary>
        public static void Busy()
        {
            const string parameter = "WN/Busy";
            FeaturePrefab.Edit(BusyPrefab, root =>
            {
                var mount = FeaturePrefab.Child(root, "Mount");
                AttachUpright(mount, HumanBodyBones.Head);
                var place = FeaturePrefab.Child(mount, "Place");
                // Beside the head and a little above it, clear of ears and hats.
                place.transform.localPosition = new Vector3(0.27f, 0.2f, 0.04f);
                var model = FeaturePrefab.Model(place, Models + "/busy.fbx");
                var sign = FeaturePrefab.PathTo(root, FeaturePrefab.Bone(model, "Busy"));

                var fx = ControllerBuilder.Rebuild(Generated + "/busy-fx.controller");
                PopToggle.Layer(fx, "Busy Sign", parameter, sign, (clip, phase) =>
                {
                    if (phase != "on") return;
                    // It rocks a little, so it reads as held up rather than stuck on.
                    var rock = new AnimationCurve(new Keyframe(0f, -5f), new Keyframe(1.3f, 5f), new Keyframe(2.6f, -5f));
                    for (var key = 0; key < rock.length; key++) rock.SmoothTangents(key, 0f);
                    clip.Curve(sign, typeof(Transform), "localEulerAnglesRaw.z", rock).Loop();
                });
                fx.Save();

                FeaturePrefab.Merge(root, fx.Controller);
                FeaturePrefab.Parameters(root, FeaturePrefab.SyncedBool(parameter));
                FeaturePrefab.InstallMenu(root);
                FeaturePrefab.MenuToggle(root, "Busy", "busy", parameter);
                FeaturePrefab.Describe(root, "busy-sign", "Busy sign", "busy", "busy sign", 15, joinAvatarMesh: true);
            });
        }

        /// <summary>All the tricks behind one "Tricks" menu entry.</summary>
        private static void Bundle()
        {
            FeaturePrefab.Edit(BundlePrefab, root =>
            {
                FeaturePrefab.InstallMenu(root);
                FeaturePrefab.MenuFolder(root, "Tricks", "tricks");
                var wanted = new[] { HammerPrefab, VanishPrefab, CensorPrefab, BusyPrefab }
                    .Select(path => AssetDatabase.LoadAssetAtPath<GameObject>(path)).ToList();
                foreach (var child in root.transform.Cast<Transform>().ToList())
                {
                    if (!wanted.Contains(PrefabUtility.GetCorrespondingObjectFromSource(child.gameObject)))
                        Object.DestroyImmediate(child.gameObject);
                }

                for (var i = 0; i < wanted.Count; i++)
                {
                    var prefab = wanted[i];
                    var instance = root.transform.Cast<Transform>()
                                       .Select(child => child.gameObject)
                                       .FirstOrDefault(child => PrefabUtility.GetCorrespondingObjectFromSource(child) == prefab)
                                   ?? (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
                    // The menu lists them in the order they sit in.
                    instance.transform.SetSiblingIndex(i);
                    // Each trick installs itself at the top of the menu when
                    // used alone; inside the set the folder above does it.
                    var installer = instance.GetComponent<ModularAvatarMenuInstaller>();
                    if (installer != null) Object.DestroyImmediate(installer);
                }
            });
        }

        /// <summary>
        /// Moves an object onto a bone at build time but leaves it upright,
        /// so offsets below it are in the avatar's own directions whichever
        /// way the rig's bone axes happen to point.
        /// </summary>
        private static void AttachUpright(GameObject target, HumanBodyBones bone)
        {
            FeaturePrefab.AttachToBone(target, bone);
            target.GetComponent<ModularAvatarBoneProxy>().attachmentMode = BoneProxyAttachmentMode.AsChildKeepRotation;
        }

        private static void SetLocally(VRCAvatarParameterDriver driver, string parameter, float value)
        {
            driver.localOnly = true;
            driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>
            {
                new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = parameter, value = value },
            };
        }

        private static ParameterConfig Unsynced(string name)
        {
            return new ParameterConfig { nameOrPrefix = name, syncType = ParameterSyncType.NotSynced, localOnly = true };
        }
    }
}
