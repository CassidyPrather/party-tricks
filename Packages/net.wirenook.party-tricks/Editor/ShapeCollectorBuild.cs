using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.Contact.Components;
using VRC.SDKBase;
using Wirenook.Assets.Editor;
using Wirenook.WorldSync.Editor;

namespace Wirenook.ShapeCollector.Editor
{
    /// <summary>
    /// Generates the shape collector: a course the wearer lays out in any
    /// world, then opens to the instance. Three blue shapes are collected in
    /// order by walking into them, only the next one showing at a time, and
    /// when the last is taken a gate goes away.
    ///
    /// Six things are placed: the three shapes, the two ends of the gate and
    /// a sign that names the next shape. They are set down with a
    /// <see cref="Placer"/>, as everything left standing in the world is:
    /// the wearer picks a thing in the menu, points where it goes (with a
    /// hand in VR, with the head at a desk), turns it with the wrist or the
    /// menu's dial, and pushes the button over the wrist with the other
    /// hand, or picks "Set down". All six ride one bus, so they cost what
    /// one synced position and heading would, and one synced bit each.
    ///
    /// While it is being laid out, the course is the wearer's alone and
    /// drawn as a spectre; the thing in hand is a hologram whatever else is
    /// going on. Opened, everyone sees what the game has on show.
    ///
    /// Everything shown is one skinned mesh whose bones are held on the
    /// placer's things. A thing left in the world has to be drawn apart from
    /// the avatar's own mesh, and one mesh with a bone per thing is one mesh
    /// and one material slot however many things there are.
    ///
    /// The gate is two posts and a lattice between them. The lattice is
    /// skinned to pairs of bones, one of each pair under each post, every
    /// piece of it weighted to sit a fixed share of the way from one to the
    /// other. It fills the gap however wide that is, and nothing here has
    /// to hold it there or know the width.
    ///
    /// The wearer's client keeps score. Contacts on the shapes feel any
    /// avatar's standard body contacts, and the count of shapes taken is one
    /// synced number that every client shows the course from.
    /// </summary>
    public static class ShapeCollectorBuild
    {
        public const string Package = "Packages/net.wirenook.party-tricks";
        private const string Models = Package + "/Models";
        private const string Generated = Package + "/Generated";
        private const string Prefabs = Package + "/Prefabs";

        public const string CoursePrefab = Prefabs + "/Wirenook Shape Collector.prefab";
        public const string Controller = Generated + "/shape-collector-fx.controller";

        /// <summary>The model's mesh, tagged with which thing each vertex belongs to (<see cref="Hologram"/>).</summary>
        private const string TaggedMesh = Generated + "/shapes-tagged.asset";

        /// <summary>Prefix for the placer's parameters; its bus is <see cref="BusPrefix"/>.</summary>
        public const string Prefix = "SC";
        public const string BusPrefix = Prefix + "/Bus";

        /// <summary>What the placer's layers are named with.</summary>
        private const string Layers = "SC Placer";

        /// <summary>Synced: the course is open to the instance.</summary>
        public const string Live = "SC/Live";

        /// <summary>
        /// Synced: how many shapes have been taken, 0 to 3, in two bits
        /// rather than an eight-bit number (<see cref="NextIs"/>). At 3 the
        /// gate is open. In Gray code, so that taking a shape changes one bit
        /// and nobody is ever shown a count that was not reached.
        /// </summary>
        public const string NextOnes = "SC/Next/1";
        public const string NextTwos = "SC/Next/2";
        public const string Reset = "SC/Reset";

        private static readonly string[] ShapeNames = { "Tri", "Square", "Circle" };
        private static readonly string[] ShapeLabels = { "Triangle", "Square", "Circle" };
        private const int PostA = 4;
        private const int PostB = 5;
        private const int Sign = 6;
        public const int Slots = 6;

        /// <summary>Metres above the spot they are set down on that the shapes hover, about chest height.</summary>
        public const float HoverMetres = 1.1f;

        private static readonly string[] Ends = { "A", "B" };

        /// <summary>
        /// The pairs of bones the gate's lattice hangs between: an upper jaw
        /// and a lower one. <c>SPANS</c> in blender/build_props.py has the
        /// same names.
        /// </summary>
        private static readonly string[] Spans = { "Curtain", "Teeth" };

        /// <summary>
        /// How far each end of each jaw rises and falls. The model leaves
        /// more room than twice this between one jaw's tips and the other's
        /// beam.
        /// </summary>
        private const float BobMetres = 0.04f;
        private const float BobSeconds = 6f;

        /// <summary>One turn of the crown on a post. Its swelling fits a whole number of times into this.</summary>
        private const float CrownSeconds = 16f;
        private const float CrownPulseSeconds = 4f;

        private static string Hit(int shape) => "SC/Hit" + shape;

        /// <summary>
        /// Checks the course's bus as far as the editor can (see
        /// <see cref="AnchorBusCheck"/>), and that the course is drawn as a
        /// spectre while it is laid out and the thing in hand as a hologram.
        /// </summary>
        [MenuItem("Tools/Wirenook/Shape Collector/Verify")]
        public static string Verify()
        {
            var report = AnchorBusCheck.Run(CoursePrefab, Controller, BusPrefix, Slots, Prefix + "/Place", Prefix + "/Clear", Prefix + "/Air",
                wanted: ShapeNames.Concat(new[] { "PostA", "PostB", "Sign" }).Select(name => Prefix + "/" + name).ToArray());
            var problems = new List<string>();
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(Controller);
            foreach (var layer in new[] { "SC Layout", Layers + " Hologram", Layers + " Ray", Layers + " Button" })
                if (controller.layers.All(known => known.name != layer))
                    problems.Add("The course has no " + layer + " layer.");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CoursePrefab);
            var skin = prefab.transform.Find("Course").GetComponentInChildren<SkinnedMeshRenderer>(true);
            var uvs = new List<Vector2>();
            skin.sharedMesh.GetUVs(Hologram.Channel, uvs);
            var tagged = Enumerable.Range(1, Slots).Count(slot => uvs.Any(uv => Mathf.Approximately(uv.x, -slot) && Mathf.Approximately(uv.y, Hologram.Marker)));
            if (tagged != Slots) problems.Add("Only " + tagged + " of the " + Slots + " things have vertices tagged for a hologram.");
            var score = Score(problems);
            var text = report.TrimEnd();
            var busOk = text == "ok" || text.EndsWith("\nok", StringComparison.Ordinal);
            if (busOk) text = text.Substring(0, text.Length - 2).TrimEnd();
            if (problems.Count == 0) text += "\nHologram: all " + Slots + " things tagged; the course a spectre while it is laid out\n" + score;
            report = text + "\n" + (problems.Count > 0 ? "FAILED\n  " + string.Join("\n  ", problems) : busOk ? "ok" : "");
            Debug.Log("[shape-collector] " + report);
            return report;
        }

        /// <summary>
        /// The game, on the wearer's client: shapes walked into in turn count
        /// one, two, three in the two synced bits, one walked into out of
        /// turn counts for nothing, and "Start Over" goes back to none.
        /// </summary>
        private static string Score(List<string> problems)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CoursePrefab);
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(Controller);
            var grid = new Wirenook.WorldSync.Core.WorldGrid(512f);
            using (var wearer = new AnchorBusCheck.Client(prefab, controller, BusPrefix, true, false))
            {
                int Taken() => Enumerable.Range(0, ShapeNames.Length + 1).Select(count => (int?)count).FirstOrDefault(count =>
                    NextIs(count.Value).All(condition => (condition.Test == Condition.Kind.True) == wearer.Animator.GetBool(condition.Parameter))) ?? -1;

                void Touch(int shape)
                {
                    wearer.Animator.SetBool(Hit(shape), true);
                    wearer.Run(0.3f, grid);
                    wearer.Animator.SetBool(Hit(shape), false);
                    wearer.Run(0.3f, grid);
                }

                wearer.Animator.SetBool(Live, true);
                // Set down, and so on show: the placer takes a thing with no place off show again.
                for (var shape = 1; shape <= ShapeNames.Length; shape++)
                {
                    wearer.Animator.SetBool(BusPrefix + "/" + shape + "/Set", true);
                    wearer.Animator.SetBool(Prefix + "/" + ShapeNames[shape - 1], true);
                }

                wearer.Run(0.5f, grid);
                Touch(2);
                if (Taken() != 0) problems.Add("The square counted when it was walked into first.");
                var counts = new List<int>();
                for (var shape = 1; shape <= ShapeNames.Length; shape++)
                {
                    Touch(shape);
                    counts.Add(Taken());
                }

                if (!counts.SequenceEqual(Enumerable.Range(1, ShapeNames.Length)))
                    problems.Add("Walking into the shapes in turn counted " + string.Join(", ", counts) + ".");
                wearer.Animator.SetBool(Reset, true);
                wearer.Run(0.3f, grid);
                wearer.Animator.SetBool(Reset, false);
                wearer.Run(0.3f, grid);
                if (Taken() != 0) problems.Add("Start Over left " + Taken() + " shapes taken.");
                return "Score: in turn " + string.Join(", ", counts) + ", in two synced bits; out of turn, nothing; Start Over, " + Taken();
            }
        }

        [MenuItem("Tools/Wirenook/Shape Collector/Rebuild")]
        public static void Rebuild()
        {
            Placer.Prepare();
            FeaturePrefab.Edit(CoursePrefab, root =>
            {
                // Places of a build that set things down a step ahead, with no aiming.
                foreach (var stale in new[] { "Carry Chest", "Carry Ground" })
                {
                    var old = root.transform.Find(stale);
                    if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
                }

                var ray = PlacerRay.Configure(root, Prefix);
                var labels = ShapeLabels.Concat(new[] { "Gate Left", "Gate Right", "Sign" }).ToArray();
                var names = ShapeNames.Concat(new[] { "PostA", "PostB", "Sign" }).ToArray();
                var placer = Placer.Configure(root, ray, new PlacerOptions
                {
                    Prefix = Prefix,
                    Layers = Layers,
                    // Both: the wrist and the button in VR, the menu's dial and "Set down" at a desk.
                    Hands = true,
                    Dial = true,
                    MenuSet = true,
                    Values = false,
                }, names.Select(name => new PlacerPlan(name)).ToArray());

                var model = FeaturePrefab.Model(FeaturePrefab.Child(root, "Course"), Models + "/shapes.fbx");
                Transform Bone(string name) => FeaturePrefab.Bone(model, "Shapes." + name);
                string Path(string name) => FeaturePrefab.PathTo(root, Bone(name));
                PlacerThing Thing(int slot) => placer.Things[slot - 1];

                // The shapes hover over the spot they are set down on; the gate and the sign stand on it.
                for (var shape = 1; shape <= ShapeNames.Length; shape++)
                    placer.Hold(Bone(ShapeNames[shape - 1]), Thing(shape), new Vector3(0f, HoverMetres, 0f));
                // A post has no front, and the lattice between two of them only lies
                // straight while both are turned alike: they keep the world's axes.
                placer.Hold(Bone("PostA"), Thing(PostA), Vector3.zero, upright: true);
                placer.Hold(Bone("PostB"), Thing(PostB), Vector3.zero, upright: true);
                placer.Hold(Bone("Sign"), Thing(Sign), Vector3.zero);

                // Drawn wherever its bones are, and the thing in hand a hologram.
                var skin = model.GetComponentInChildren<SkinnedMeshRenderer>(true);
                placer.Reach(skin, TaggedMesh);
                // The mark the wearer aims with and the button, in a small mesh of their own.
                placer.BuildShapes(Generated + "/shape-collector-placer.asset");
                // The bounds this course used to keep for itself, before the placer's.
                var world = placer.Bus.Pose(1).parent.parent;
                foreach (Transform child in world)
                    if (child.name == "Extent" && child != placer.Extent) UnityEngine.Object.DestroyImmediate(child.gameObject);

                for (var shape = 1; shape <= ShapeNames.Length; shape++)
                {
                    var touch = FeaturePrefab.Ensure<VRCContactReceiver>(FeaturePrefab.Child(Bone(ShapeNames[shape - 1]).gameObject, "Touch"));
                    touch.shapeType = ContactBase.ShapeType.Sphere;
                    touch.radius = 0.45f;
                    // Only the wearer's client keeps score.
                    touch.localOnly = true;
                    touch.allowSelf = true;
                    touch.allowOthers = true;
                    // VRChat gives every avatar contacts with these tags.
                    touch.collisionTags = new List<string> { "Head", "Torso", "Hand", "Foot", "Finger" };
                    touch.receiverType = ContactReceiver.ReceiverType.Constant;
                    touch.parameter = Hit(shape);
                }

                WirenookSounds.Source(root);

                var fx = ControllerBuilder.Rebuild(Controller);
                fx.Bool(Live).Bool(NextOnes).Bool(NextTwos).Bool(Reset).Bool("IsLocal");
                for (var shape = 1; shape <= ShapeNames.Length; shape++) fx.Bool(Hit(shape));
                placer.AddLayers(fx);
                ray.AddLayers(fx, placer);

                // Who sees a thing: everyone once the course is open and the
                // game has it on show; the wearer alone, all of it, while it
                // is laid out; and the wearer while they put it down.
                // Live, it is on show while any one of the sets in <live> holds.
                List<List<Condition>> When(int slot, params List<Condition>[] live)
                {
                    var thing = Thing(slot);
                    var standing = new[] { Is(thing.Placed), Is(thing.On) };
                    var sets = (live.Length == 0 ? new[] { new List<Condition>() } : live)
                        .Select(also => standing.Concat(new[] { Is(Live) }).Concat(also).ToList()).ToList();
                    sets.Add(standing.Concat(new[] { Is("IsLocal"), Not(Live) }).ToList());
                    sets.Add(new List<Condition> { Is("IsLocal"), Equal(placer.Aim, slot) });
                    sets.Add(new List<Condition> { Is("IsLocal"), Equal(placer.Arming, slot) });
                    return sets;
                }

                for (var shape = 1; shape <= ShapeNames.Length; shape++)
                {
                    var spin = Path(ShapeNames[shape - 1] + "Spin");
                    Shown(fx, placer, "SC " + ShapeLabels[shape - 1], new[] { spin },
                        When(shape, NextIs(shape - 1)), (clip, phase) =>
                        {
                            if (phase != "on") return;
                            clip.Curve(spin, typeof(Transform), "localEulerAnglesRaw.y", AnimationCurve.Linear(0f, 0f, 4f, 360f)).Loop();
                        });
                }

                // Fewer than all three taken. All three is the twos bit alone
                // (Gray code: 00, 01, 11, 10), so: the ones bit set, or the twos clear.
                var shut = new[] { new List<Condition> { Is(NextOnes) }, new List<Condition> { Not(NextTwos) } };
                for (var end = 0; end < Ends.Length; end++)
                {
                    var letter = Ends[end];
                    var crown = Path("Crown" + letter);
                    // Later layers unfold the lattice and the lantern's
                    // pictures. This one, which shows the post they are
                    // under, holds them folded as well: Avatar Optimizer
                    // has dropped the curves of a bone that only a later
                    // layer scaled.
                    var folded = Spans.Select(span => Path(span + letter))
                        .Concat(ShapeNames.Select(shape => Path("Lamp" + shape + letter))).ToList();
                    // The crowns turn against each other.
                    var turn = end == 0 ? 360f : -360f;
                    Shown(fx, placer, end == 0 ? "SC Gate Left" : "SC Gate Right", new[] { Path("Post" + letter) },
                        When(end == 0 ? PostA : PostB, shut), (clip, phase) =>
                        {
                            foreach (var path in folded) PopToggle.Scale(clip, path, AnimationCurve.Constant(0f, 1f / 60f, 0f));
                            if (phase != "on") return;
                            clip.Constant(crown, typeof(Transform), "localEulerAnglesRaw.x", 0f)
                                .Curve(crown, typeof(Transform), "localEulerAnglesRaw.y", AnimationCurve.Linear(0f, 0f, CrownSeconds, turn))
                                .Constant(crown, typeof(Transform), "localEulerAnglesRaw.z", 0f);
                            PopToggle.Scale(clip, crown, Wave(1.06f, 0.06f, CrownPulseSeconds, 0.75f, CrownSeconds));
                            clip.Loop();
                        });
                }

                // The lattice, once there are two posts standing for it to
                // hang between. Each end of each jaw rises and falls a
                // quarter of a beat after the last, so the jaws work against
                // each other and a slow wave runs along them.
                var jaws = Spans.SelectMany(span => Ends.Select(letter => Bone(span + letter))).ToList();
                var bothPosts = new[] { Is(Thing(PostA).Placed), Is(Thing(PostA).On), Is(Thing(PostB).Placed), Is(Thing(PostB).On) };
                Shown(fx, placer, "SC Gate Bars", jaws.Select(jaw => FeaturePrefab.PathTo(root, jaw)).ToList(),
                    new List<List<Condition>>
                    {
                        bothPosts.Concat(new[] { Is(Live) }).Concat(shut[0]).ToList(),
                        bothPosts.Concat(new[] { Is(Live) }).Concat(shut[1]).ToList(),
                        bothPosts.Concat(new[] { Is("IsLocal"), Not(Live) }).ToList(),
                    }, (clip, phase) =>
                    {
                        if (phase != "on" && phase != "appear") return;
                        for (var jaw = 0; jaw < jaws.Count; jaw++)
                        {
                            var path = FeaturePrefab.PathTo(root, jaws[jaw]);
                            var rest = jaws[jaw].localPosition;
                            var bob = Wave(rest.y, BobMetres, BobSeconds, jaw / (float)jaws.Count, BobSeconds);
                            // It arrives where its bobbing starts.
                            if (phase == "appear") bob = AnimationCurve.Constant(0f, 1f / 60f, bob.Evaluate(0f));
                            clip.Constant(path, typeof(Transform), "m_LocalPosition.x", rest.x)
                                .Curve(path, typeof(Transform), "m_LocalPosition.y", bob)
                                .Constant(path, typeof(Transform), "m_LocalPosition.z", rest.z);
                        }

                        if (phase == "on") clip.Loop();
                    });

                Shown(fx, placer, "SC Sign", new[] { Path("Sign") }, When(Sign));
                for (var shape = 1; shape <= ShapeNames.Length; shape++)
                {
                    // The sign's picture, and the same one in the lantern on each post.
                    var name = ShapeNames[shape - 1];
                    Shown(fx, null, "SC Sign " + ShapeLabels[shape - 1],
                        new[] { Path("Sign" + name) }.Concat(Ends.Select(letter => Path("Lamp" + name + letter))).ToList(),
                        new List<List<Condition>> { NextIs(shape - 1) });
                }

                Shown(fx, null, "SC Sign Open", new[] { Path("SignOpen") },
                    new List<List<Condition>> { NextIs(ShapeNames.Length) });

                // Laid out and not open yet, the course is a spectre: it is only there for the wearer.
                var skinPath = FeaturePrefab.PathTo(root, skin.transform);
                AnimationClip Spectral(bool spectral) => fx.Clip("SC layout " + (spectral ? "spectral" : "solid"), clip =>
                    clip.Material<SkinnedMeshRenderer>(skinPath, Hologram.Spectral, spectral ? 1f : 0f));
                var layout = fx.Layer("SC Layout");
                var solid = layout.State("Solid", Spectral(false));
                var spectre = layout.State("Spectral", Spectral(true));
                solid.To(spectre).IfTrue("IsLocal").IfFalse(Live);
                spectre.To(solid).IfFalse("IsLocal").Or().IfTrue(Live);

                // Keeping score, on the wearer's client. Each shape counts
                // only while it is the next one, and on show.
                var game = fx.Layer("SC Game");
                var taken = new List<StateBuilder>();
                for (var count = 0; count <= ShapeNames.Length; count++)
                {
                    var value = count;
                    var state = game.State("Taken " + count);
                    state.Behaviour<VRCAvatarParameterDriver>(driver =>
                    {
                        driver.localOnly = true;
                        driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>
                        {
                            new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = NextOnes, value = Gray(value) & 1 },
                            new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = NextTwos, value = (Gray(value) >> 1) & 1 },
                        };
                    });
                    taken.Add(state);
                }

                for (var count = 0; count < ShapeNames.Length; count++)
                    taken[count].To(taken[count + 1]).IfTrue("IsLocal").IfTrue(Live).IfTrue(Hit(count + 1))
                        .IfTrue(Thing(count + 1).On).NotEqual(placer.Aim, count + 1);
                // Closing the course, or asking to, starts it over.
                for (var count = 1; count <= ShapeNames.Length; count++)
                    taken[count].To(taken[0]).IfTrue(Reset).Or().IfFalse(Live);

                // A shape has been taken.
                var chime = fx.Layer("SC Chime");
                var quiet = chime.State("Quiet");
                chime.Any(quiet).IfFalse(NextOnes).IfFalse(NextTwos).Or().IfFalse(Live);
                for (var count = 1; count <= ShapeNames.Length; count++)
                {
                    var rang = chime.State("Rang " + count);
                    WirenookSounds.PlayOnEnter(rang, WirenookSounds.SourceName, "collect");
                    var ring = chime.Any(rang).IfTrue(Live);
                    foreach (var condition in NextIs(count)) condition.AddTo(ring);
                }

                fx.Save();

                FeaturePrefab.Merge(root, fx.Controller);
                var parameters = placer.Parameters().Concat(ray.Parameters()).ToList();
                parameters.Add(FeaturePrefab.SyncedBool(Live));
                parameters.Add(FeaturePrefab.SyncedBool(NextOnes));
                parameters.Add(FeaturePrefab.SyncedBool(NextTwos));
                // In the menu, so it is an expression parameter; nobody else needs it, so it is not sent.
                parameters.Add(new ParameterConfig { nameOrPrefix = Reset, syncType = ParameterSyncType.Bool, localOnly = true });
                for (var shape = 1; shape <= ShapeNames.Length; shape++)
                    parameters.Add(new ParameterConfig { nameOrPrefix = Hit(shape), syncType = ParameterSyncType.NotSynced, localOnly = true });
                FeaturePrefab.Parameters(root, parameters.ToArray());

                FeaturePrefab.InstallMenu(root);
                FeaturePrefab.MenuFolder(root, "Shape Course", "shape-course");
                var placing = FeaturePrefab.Child(root, "Menu Place");
                FeaturePrefab.MenuFolder(placing, "Place", "place");
                for (var slot = 1; slot <= Slots; slot++)
                    {
                    // Each piece has its own picture: "Gate Left" is gate-left, "Circle" is shape-circle.
                    var label = labels[slot - 1];
                    var icon = label.ToLowerInvariant().Replace(' ', '-');
                    if (slot <= ShapeLabels.Length) icon = "shape-" + icon;
                    placer.MenuAim(FeaturePrefab.Child(placing, "Menu " + slot), Thing(slot), label, icon);
                }
                placer.MenuSet(FeaturePrefab.Child(placing, "Menu Set"));
                FeaturePrefab.MenuToggle(FeaturePrefab.Child(root, "Menu Live"), "Open Course", "course-live", Live);
                FeaturePrefab.MenuButton(FeaturePrefab.Child(root, "Menu Reset"), "Start Over", "reset", Reset);
                placer.MenuClear(FeaturePrefab.Child(root, "Menu Clear"), "Clear All");
                FeaturePrefab.Describe(root, "shape-collector", "Shape collector", "tricks", "shape collector", 5);
            });
            AssetDatabase.SaveAssets();
            Debug.Log("[shape-collector] Rebuilt the course.");
        }

        /// <summary>
        /// A layer that pops some bones in while any one set of conditions
        /// holds, and away when none does; with the placer's bounds kept
        /// whole while it does, for a layer that shows a thing.
        /// </summary>
        private static void Shown(ControllerBuilder fx, Placer placer, string name, IReadOnlyList<string> paths, List<List<Condition>> when,
            Action<ClipBuilder, string> extras = null)
        {
            PopToggle.Layer(fx, name, paths[0], on => AnyOf(on, when), off => AnyOf(off, Condition.NoneOf(when)), (clip, phase) =>
            {
                // The first bone's curve is the layer's own; the rest follow it.
                var seconds = phase == "appear" ? PopToggle.AppearSeconds : phase == "disappear" ? PopToggle.DisappearSeconds : 1f / 60f;
                var scale = phase == "appear" ? PopToggle.Overshoot(0f, 1f, seconds)
                    : phase == "disappear" ? PopToggle.Overshoot(1f, 0f, seconds)
                    : AnimationCurve.Constant(0f, seconds, phase == "on" ? 1f : 0f);
                foreach (var path in paths.Skip(1)) PopToggle.Scale(clip, path, scale);
                if (placer != null && phase != "off") placer.KeepDrawn(clip);
                extras?.Invoke(clip, phase);
            });
        }

        /// <summary>
        /// A sine about <paramref name="centre"/>, <paramref name="seconds"/>
        /// long and keyed with its own slopes, so that a clip which holds a
        /// whole number of periods loops without a seam.
        /// </summary>
        /// <param name="turns">Where in its period it starts, as a fraction of one.</param>
        private static AnimationCurve Wave(float centre, float swing, float period, float turns, float seconds)
        {
            const int KeysPerPeriod = 8;
            var count = Mathf.Max(1, Mathf.RoundToInt(seconds / period * KeysPerPeriod));
            var keys = new Keyframe[count + 1];
            for (var key = 0; key <= count; key++)
            {
                var time = seconds * key / count;
                var angle = 2f * Mathf.PI * (time / period + turns);
                var slope = swing * 2f * Mathf.PI / period * Mathf.Cos(angle);
                keys[key] = new Keyframe(time, centre + swing * Mathf.Sin(angle), slope, slope);
            }

            return new AnimationCurve(keys);
        }

        /// <summary>Makes a transition fire when every condition of any one set holds.</summary>
        private static void AnyOf(TransitionBuilder transition, List<List<Condition>> sets)
        {
            if (sets.Count == 0)
            {
                // Never: a transition with no conditions would fire at once.
                transition.IfTrue("IsLocal").IfFalse("IsLocal");
                return;
            }

            for (var i = 0; i < sets.Count; i++)
            {
                if (i > 0) transition.Or();
                foreach (var condition in sets[i]) condition.AddTo(transition);
            }
        }

        private static Condition Is(string parameter) => new Condition(parameter, Condition.Kind.True, 0);
        private static Condition Not(string parameter) => new Condition(parameter, Condition.Kind.False, 0);
        private static Condition Equal(string parameter, int value) => new Condition(parameter, Condition.Kind.Equal, value);

        /// <summary>A count in Gray code: one bit changes from each number to the next.</summary>
        private static int Gray(int count) => count ^ (count >> 1);

        /// <summary>The two bits' tests for this many shapes taken.</summary>
        private static List<Condition> NextIs(int count)
        {
            var gray = Gray(count);
            return new List<Condition> { (gray & 1) != 0 ? Is(NextOnes) : Not(NextOnes), (gray & 2) != 0 ? Is(NextTwos) : Not(NextTwos) };
        }
    }

    /// <summary>One test of one animator parameter, with its opposite.</summary>
    internal readonly struct Condition : IEquatable<Condition>
    {
        public enum Kind
        {
            True,
            False,
            Equal,
            NotEqual,
            Less,
            Greater,
        }

        public readonly string Parameter;
        public readonly Kind Test;
        public readonly int Value;

        public Condition(string parameter, Kind test, int value)
        {
            Parameter = parameter;
            Test = test;
            Value = value;
        }

        /// <summary>The test that holds exactly when this one does not. Numbers are whole.</summary>
        public Condition Opposite
        {
            get
            {
                switch (Test)
                {
                    case Kind.True: return new Condition(Parameter, Kind.False, 0);
                    case Kind.False: return new Condition(Parameter, Kind.True, 0);
                    case Kind.Equal: return new Condition(Parameter, Kind.NotEqual, Value);
                    case Kind.NotEqual: return new Condition(Parameter, Kind.Equal, Value);
                    case Kind.Less: return new Condition(Parameter, Kind.Greater, Value - 1);
                    default: return new Condition(Parameter, Kind.Less, Value + 1);
                }
            }
        }

        public void AddTo(TransitionBuilder transition)
        {
            switch (Test)
            {
                case Kind.True: transition.IfTrue(Parameter); break;
                case Kind.False: transition.IfFalse(Parameter); break;
                case Kind.Equal: transition.Equal(Parameter, Value); break;
                case Kind.NotEqual: transition.NotEqual(Parameter, Value); break;
                case Kind.Less: transition.Less(Parameter, Value); break;
                default: transition.Greater(Parameter, Value); break;
            }
        }

        public bool Equals(Condition other) => Parameter == other.Parameter && Test == other.Test && Value == other.Value;
        public override bool Equals(object other) => other is Condition condition && Equals(condition);
        public override int GetHashCode() => (Parameter ?? "").GetHashCode() ^ ((int)Test * 397) ^ Value;

        /// <summary>
        /// Turns "none of these hold" into "one of these holds". Each entry
        /// is a set of conditions that must all hold; so is each entry of
        /// the result. Sets that would need a condition both to hold and to
        /// fail are dropped.
        /// </summary>
        public static List<List<Condition>> NoneOf(IEnumerable<List<Condition>> anyOf)
        {
            var result = new List<List<Condition>> { new List<Condition>() };
            foreach (var all in anyOf)
            {
                var next = new List<List<Condition>>();
                foreach (var chosen in result)
                {
                    foreach (var condition in all)
                    {
                        if (chosen.Contains(condition)) continue;
                        var extended = new List<Condition>(chosen);
                        if (!extended.Contains(condition.Opposite)) extended.Add(condition.Opposite);
                        if (!next.Any(known => known.Count == extended.Count && known.All(extended.Contains))) next.Add(extended);
                    }
                }

                result = next;
            }

            return result;
        }
    }
}
