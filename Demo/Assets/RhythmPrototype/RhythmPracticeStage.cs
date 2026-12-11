using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace RhythmPrototype
{
    public sealed partial class RhythmPractice
    {
        const int ArcSteps = 32;
        const int SparkCount = 25;

        readonly List<Object> generatedAssets = new();
        readonly Vector3[] arcVertices = new Vector3[(ArcSteps + 1) * 3];
        readonly Color[] arcColors = new Color[(ArcSteps + 1) * 3];
        readonly Transform[] sparks = new Transform[SparkCount];
        readonly Vector3[] sparkVelocities = new Vector3[SparkCount];
        Transform player, body, swordArm, freeArm, leftLeg, rightLeg;
        Transform targetBase, targetBody;
        Renderer bladeArc;
        Mesh arcMesh;
        Light hitLight;
        Vector3 cameraAnchor;
        Quaternion cameraFacing = Quaternion.identity;
        float walkPhase, moveBlend, hitAge = 10f;
        int hitTier, activeSparks;
        Vector3 hitOrigin, hitAway;

        float SwingDuration => swingTier == 4 ? .47f : .32f;
        float StrikeTime => swingTier == 4 ? .13f : .092f;

        void BuildStage()
        {
            sampleFloor.enabled = false;
            gameCamera.clearFlags = CameraClearFlags.SolidColor;
            gameCamera.backgroundColor = new Color(.037f, .060f, .079f);
            gameCamera.fieldOfView = 42f;
            keyLight.transform.rotation = Quaternion.Euler(48f, -37f, 0f);
            keyLight.color = new Color(.73f, .84f, 1f);
            keyLight.intensity = 1.45f;
            keyLight.shadows = LightShadows.Soft;

            var stone = Lit(new Color(.15f, .21f, .25f));
            var slate = Lit(new Color(.095f, .13f, .17f));
            var trim = Lit(new Color(.24f, .34f, .39f), .48f);
            var cloth = Lit(new Color(.082f, .20f, .24f));
            var armor = Lit(new Color(.57f, .72f, .74f), .24f);
            var dark = Lit(new Color(.040f, .057f, .070f));
            var wood = Lit(new Color(.36f, .22f, .14f));
            var brass = Lit(new Color(.83f, .51f, .24f), .28f);
            var steel = Lit(new Color(.81f, .94f, 1f), .28f);
            var teal = Glow(new Color(.30f, .83f, .86f, .75f));
            var amber = Glow(new Color(1f, .62f, .29f, .89f));

            Part(PrimitiveType.Cube, transform, slate, new Vector3(0, -.28f, 0), new Vector3(90f, .30f, 90f));
            Part(PrimitiveType.Cylinder, transform, trim, new Vector3(0, -.18f, 0), new Vector3(12.2f, .15f, 12.2f));
            Part(PrimitiveType.Cylinder, transform, stone, new Vector3(0, -.11f, 0), new Vector3(12f, .11f, 12f));
            Ring(teal, 5.86f, .025f);
            Ring(amber, 2.4f, .017f, new Vector3(0, .013f, 1.25f));
            for (int i = 0; i < 24; i++)
            {
                float angle = i * Mathf.PI / 12f;
                var point = new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle)) * 5.61f;
                var mark = Part(PrimitiveType.Cube, transform, trim, point + Vector3.up * .008f,
                    new Vector3(.047f, .013f, i % 3 == 0 ? .24f : .096f));
                mark.localRotation = Quaternion.Euler(0, i * 15f, 0);
            }

            for (int i = 0; i < 11; i++)
            {
                float x = (i - 5) * 2.05f;
                float z = 7.3f + Mathf.Sin(i * 1.75f) * 1.3f;
                float height = 2.5f + Mathf.Sin(i * 2.33f) * 1.35f;
                Part(PrimitiveType.Cube, transform, slate, new Vector3(x, height / 2f - .13f, z),
                    new Vector3(.8f, height, .88f));
                if (i % 2 == 0)
                    Part(PrimitiveType.Cube, transform, teal, new Vector3(x, height * .8f, z - .452f),
                        new Vector3(.092f, height * .23f, .015f));
            }

            PointLight("Warm rim", new Vector3(3.4f, 2.9f, 3.5f), new Color(1f, .53f, .28f), 8f, 17f);
            PointLight("Cool fill", new Vector3(-4f, 2.1f, -1.5f), new Color(.34f, .74f, 1f), 8f, 14f);
            hitLight = PointLight("Impact light", Vector3.zero, Color.white, 3.6f, 0f);

            player = Pivot("Player", transform, new Vector3(0, 0, -.83f));
            body = Pivot("Torso", player, Vector3.zero);
            Part(PrimitiveType.Cube, body, cloth, new Vector3(0, 1.14f, 0), new Vector3(.46f, .54f, .32f));
            Part(PrimitiveType.Cube, body, armor, new Vector3(0, 1.37f, .015f), new Vector3(.57f, .18f, .34f));
            Part(PrimitiveType.Cube, body, dark, new Vector3(0, .89f, 0), new Vector3(.39f, .16f, .32f));
            Part(PrimitiveType.Cube, body, teal, new Vector3(0, 1.31f, -.176f), new Vector3(.092f, .25f, .025f));
            Part(PrimitiveType.Sphere, body, dark, new Vector3(0, 1.65f, 0), new Vector3(.34f, .39f, .33f));
            Part(PrimitiveType.Cube, body, armor, new Vector3(0, 1.70f, -.003f), new Vector3(.29f, .17f, .30f));
            leftLeg = BuildLeg(-.13f, cloth, dark);
            rightLeg = BuildLeg(.13f, cloth, dark);
            freeArm = Pivot("Left arm", body, new Vector3(-.32f, 1.36f, 0));
            Part(PrimitiveType.Cube, freeArm, armor, new Vector3(0, -.10f, 0), new Vector3(.17f, .26f, .22f));
            Part(PrimitiveType.Cube, freeArm, cloth, new Vector3(0, -.29f, .035f), new Vector3(.14f, .22f, .14f));
            swordArm = Pivot("Sword arm", player, Vector3.zero);
            Part(PrimitiveType.Sphere, swordArm, armor, new Vector3(0, 0, .07f), new Vector3(.25f, .24f, .29f));
            Part(PrimitiveType.Cube, swordArm, cloth, new Vector3(0, -.025f, .28f), new Vector3(.16f, .16f, .42f));
            Part(PrimitiveType.Cube, swordArm, dark, new Vector3(0, 0, .51f), new Vector3(.11f, .11f, .25f));
            Part(PrimitiveType.Cube, swordArm, brass, new Vector3(0, 0, .64f), new Vector3(.27f, .085f, .09f));
            Part(PrimitiveType.Cube, swordArm, steel, new Vector3(0, 0, 1.12f), new Vector3(.095f, .039f, .93f));
            Part(PrimitiveType.Cube, swordArm, teal, new Vector3(.033f, .019f, 1.10f), new Vector3(.023f, .011f, .89f));

            targetBase = Pivot("Training dummy", transform, new Vector3(0, 0, 1.25f));
            Part(PrimitiveType.Cylinder, targetBase, dark, new Vector3(0, .07f, 0), new Vector3(.94f, .07f, .94f));
            Part(PrimitiveType.Cylinder, targetBase, brass, new Vector3(0, .147f, 0), new Vector3(.71f, .017f, .71f));
            targetBody = Pivot("Target body", targetBase, new Vector3(0, .16f, 0));
            Part(PrimitiveType.Cube, targetBody, wood, new Vector3(0, .79f, 0), new Vector3(.18f, 1.59f, .22f));
            Part(PrimitiveType.Cube, targetBody, wood, new Vector3(0, 1.24f, 0), new Vector3(1.26f, .17f, .20f));
            Part(PrimitiveType.Sphere, targetBody, wood, new Vector3(0, 1.61f, 0), new Vector3(.39f, .41f, .38f));
            var targetPlate = Part(PrimitiveType.Cylinder, targetBody, brass, new Vector3(0, 1.00f, -.14f),
                new Vector3(.81f, .08f, .81f));
            targetPlate.localRotation = Quaternion.Euler(90, 0, 0);
            Part(PrimitiveType.Cylinder, targetPlate, dark, new Vector3(0, -1.04f, 0), new Vector3(.82f, .072f, .82f));
            Part(PrimitiveType.Cylinder, targetPlate, amber, new Vector3(0, -1.15f, 0), new Vector3(.27f, .065f, .27f));

            arcMesh = Own(new Mesh { name = "Sword arc" });
            arcMesh.MarkDynamic();
            arcMesh.vertices = arcVertices;
            arcMesh.triangles = StripTriangles(ArcSteps, 3);
            var arcMaterial = Glow(Color.white);
            arcMaterial.SetFloat("_UseVertexColor", 1f);
            bladeArc = MeshView("Sword arc", arcMesh, arcMaterial);
            bladeArc.enabled = false;

            for (int i = 0; i < SparkCount; i++)
            {
                sparks[i] = Part(PrimitiveType.Cube, transform, amber, Vector3.zero, Vector3.one);
                sparks[i].gameObject.SetActive(false);
            }

            cameraAnchor = player.position;
            PositionCamera(1f);
        }

        void MovePlayer(float dt)
        {
            var keys = Keyboard.current;
            Vector2 input = keys == null ? Vector2.zero : new Vector2(
                (keys.dKey.isPressed ? 1 : 0) - (keys.aKey.isPressed ? 1 : 0),
                (keys.wKey.isPressed ? 1 : 0) - (keys.sKey.isPressed ? 1 : 0));
            input = Vector2.ClampMagnitude(input, 1f);
            Vector3 cameraForward = Vector3.ProjectOnPlane(gameCamera.transform.forward, Vector3.up).normalized;
            Vector3 cameraRight = Vector3.Cross(Vector3.up, cameraForward);
            Vector3 position = player.position + (cameraRight * input.x + cameraForward * input.y) * (3f * dt);
            Vector3 fromTarget = position - targetBase.position;
            if (fromTarget.sqrMagnitude < .58f * .58f)
                position = targetBase.position + (player.position - targetBase.position).normalized * .58f;
            player.position = Vector3.ClampMagnitude(position, 5.18f);
            moveBlend = Mathf.MoveTowards(moveBlend, input.magnitude, dt * 8f);
            walkPhase += dt * 11f * moveBlend;
            Vector3 facing = targetBase.position - player.position;
            if (facing.sqrMagnitude > .0025f)
                player.rotation = Quaternion.LookRotation(facing, Vector3.up);
        }

        void PositionCamera(float dt)
        {
            float follow = 1f - Mathf.Exp(-dt * 9f);
            cameraAnchor = Vector3.Lerp(cameraAnchor, player.position, follow);
            cameraFacing = Quaternion.Slerp(cameraFacing, player.rotation, follow);
            Vector3 offset = cameraFacing * new Vector3(1.77f, 2.58f, -4.45f);
            gameCamera.transform.SetPositionAndRotation(cameraAnchor + offset,
                Quaternion.LookRotation(cameraFacing * new Vector3(0, 1.04f, 1.32f) - offset));
        }

        void AnimateStage(float dt)
        {
            swingAge += dt;
            if (impactPending && swingAge >= StrikeTime)
                ResolveImpact();

            float swing = Mathf.Clamp01(swingAge / SwingDuration);
            float active = Mathf.Sin(swing * Mathf.PI);
            float step = Mathf.Sin(walkPhase) * moveBlend;
            body.localPosition = new Vector3(0, Mathf.Abs(step) * .027f, active * .09f);
            body.localRotation = Quaternion.Euler(active * 11f, (swing * 2f - 1f) * active * 45f * swingDirection, 0);
            leftLeg.localRotation = Quaternion.Euler(step * 25f - active * 14f, 0, 0);
            rightLeg.localRotation = Quaternion.Euler(-step * 25f + active * 14f, 0, 0);
            freeArm.localRotation = Quaternion.Euler(-11f - step * 18f - active * 30f, 0, -19f);
            GetBladePose(swingAge, out Vector3 hand, out Quaternion rotation);
            swordArm.localPosition = hand;
            swordArm.localRotation = rotation;
            UpdateArc();
            AnimateImpact(dt);
        }

        void GetBladePose(float age, out Vector3 hand, out Quaternion rotation)
        {
            float sweepEnd = StrikeTime * 1.60f;
            float sweep = Mathf.SmoothStep(0, 1, age / sweepEnd);
            float recover = Mathf.SmoothStep(0, 1, (age - sweepEnd) / (SwingDuration - sweepEnd));
            float yaw = Mathf.Lerp(-119f, 104f, sweep) * swingDirection;
            float pitch = Mathf.Lerp(swingTier >= 3 ? -27f : -15f, 18f, sweep);
            hand = new Vector3(.31f * Mathf.Cos(sweep * Mathf.PI), Mathf.Lerp(1.38f, 1.22f, sweep),
                .18f + Mathf.Sin(sweep * Mathf.PI) * (swingTier == 4 ? .43f : .19f));
            hand = Vector3.Lerp(hand, new Vector3(.34f, 1.26f, 0), recover);
            rotation = Quaternion.Euler(Mathf.Lerp(pitch, 27f, recover), Mathf.Lerp(yaw, 51f, recover), 0f);
        }

        void UpdateArc()
        {
            float endOfSweep = StrikeTime * 1.60f;
            float tailDuration = .10f + swingTier * .034f;
            float start = Mathf.Max(0, swingAge - tailDuration);
            float end = Mathf.Min(swingAge, endOfSweep);
            bladeArc.enabled = end - start > .006f;
            if (!bladeArc.enabled)
                return;

            Color tint = tierColors[swingTier];
            for (int i = 0; i <= ArcSteps; i++)
            {
                float progress = (float)i / ArcSteps;
                GetBladePose(Mathf.Lerp(start, end, progress), out Vector3 hand, out Quaternion rotation);
                Vector3 edge = rotation * Vector3.forward;
                float width = (.27f + .13f * swingTier) * Mathf.Lerp(.30f, 1f, progress);
                int index = i * 3;
                arcVertices[index] = player.TransformPoint(hand + edge * (1.61f - width));
                arcVertices[index + 1] = player.TransformPoint(hand + edge * 1.55f);
                arcVertices[index + 2] = player.TransformPoint(hand + edge * (1.64f + .045f * swingTier));
                float alpha = progress * Mathf.Clamp01((endOfSweep - start) / .08f);
                arcColors[index] = new Color(tint.r, tint.g, tint.b, 0f);
                arcColors[index + 1] = new Color(tint.r, tint.g, tint.b, alpha * (.38f + .15f * swingTier));
                arcColors[index + 2] = new Color(tint.r, tint.g, tint.b, 0f);
            }
            arcMesh.vertices = arcVertices;
            arcMesh.colors = arcColors;
            arcMesh.RecalculateBounds();
        }

        void ReactToHit()
        {
            hitAge = 0f;
            hitTier = swingTier;
            hitAway = (targetBase.position - player.position).normalized;
            hitOrigin = targetBase.position - hitAway * .24f + Vector3.up * 1.24f;
            hitLight.transform.position = hitOrigin;
            hitLight.color = tierColors[hitTier];
            activeSparks = 5 + hitTier * 5;
            Vector3 sideways = Vector3.Cross(Vector3.up, hitAway);
            for (int i = 0; i < activeSparks; i++)
            {
                sparkVelocities[i] = sideways * Random.Range(-2.3f, 2.3f) * (1f + hitTier * .28f)
                    + Vector3.up * Random.Range(.5f, 3.1f)
                    + hitAway * Random.Range(-1.1f, .9f);
                sparks[i].position = hitOrigin;
                sparks[i].rotation = Quaternion.LookRotation(sparkVelocities[i]);
                sparks[i].gameObject.SetActive(true);
            }
        }

        void AnimateImpact(float dt)
        {
            hitAge += dt;
            float recoil = Mathf.Sin(hitAge * 25f) * Mathf.Exp(-hitAge * 10f) * (11f + hitTier * 6f);
            targetBody.localRotation = Quaternion.AngleAxis(recoil, Vector3.Cross(Vector3.up, hitAway));
            hitLight.intensity = Mathf.Clamp01(1f - hitAge / .17f) * (3f + hitTier * 4f);

            float life = .17f + hitTier * .046f;
            for (int i = 0; i < activeSparks; i++)
            {
                if (hitAge >= life)
                {
                    sparks[i].gameObject.SetActive(false);
                    continue;
                }
                float fade = 1f - hitAge / life;
                sparks[i].position = hitOrigin + sparkVelocities[i] * hitAge - Vector3.up * (4f * hitAge * hitAge);
                sparks[i].localScale = new Vector3(.018f, .018f, .18f + .04f * hitTier) * fade;
            }
            if (hitAge >= life)
                activeSparks = 0;
        }

        Transform BuildLeg(float x, Material fabric, Material boot)
        {
            var leg = Pivot("Leg", player, new Vector3(x, .83f, 0));
            Part(PrimitiveType.Cube, leg, fabric, new Vector3(0, -.23f, 0), new Vector3(.195f, .49f, .20f));
            Part(PrimitiveType.Cube, leg, boot, new Vector3(0, -.56f, 0), new Vector3(.16f, .31f, .16f));
            Part(PrimitiveType.Cube, leg, boot, new Vector3(0, -.765f, .058f), new Vector3(.19f, .13f, .31f));
            return leg;
        }

        void Ring(Material material, float radius, float width, Vector3 center = default)
        {
            const int segments = 120;
            var vertices = new Vector3[(segments + 1) * 2];
            for (int i = 0; i <= segments; i++)
            {
                float theta = i * Mathf.PI * 2f / segments;
                var radial = new Vector3(Mathf.Cos(theta), 0, Mathf.Sin(theta));
                vertices[i * 2] = center + radial * (radius - width * .5f) + Vector3.up * .006f;
                vertices[i * 2 + 1] = center + radial * (radius + width * .5f) + Vector3.up * .006f;
            }
            var mesh = Own(new Mesh { vertices = vertices, triangles = StripTriangles(segments, 2) });
            MeshView("Arena ring", mesh, material);
        }

        static int[] StripTriangles(int segments, int width)
        {
            var indices = new int[segments * (width - 1) * 6];
            int index = 0;
            for (int i = 0; i < segments; i++)
            for (int j = 0; j < width - 1; j++)
            {
                int current = i * width + j;
                int next = current + width;
                indices[index++] = current;
                indices[index++] = next;
                indices[index++] = current + 1;
                indices[index++] = current + 1;
                indices[index++] = next;
                indices[index++] = next + 1;
            }
            return indices;
        }

        MeshRenderer MeshView(string name, Mesh mesh, Material material, Transform parent = null)
        {
            var pivot = Pivot(name, parent ? parent : transform, Vector3.zero);
            pivot.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = pivot.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            return renderer;
        }

        Light PointLight(string name, Vector3 position, Color color, float range, float intensity)
        {
            var point = Pivot(name, transform, position).gameObject.AddComponent<Light>();
            point.type = LightType.Point;
            point.color = color;
            point.range = range;
            point.intensity = intensity;
            return point;
        }

        Material Lit(Color color, float metallic = 0f)
        {
            var material = Own(new Material(sampleFloor.sharedMaterial.shader));
            material.color = color;
            material.SetFloat("_Metallic", metallic);
            material.SetFloat("_Smoothness", .30f);
            return material;
        }

        Material Glow(Color color)
        {
            var material = Own(new Material(effectShader));
            material.color = color;
            return material;
        }

        static Transform Pivot(string name, Transform parent, Vector3 position)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            child.localPosition = position;
            return child;
        }

        static Transform Part(PrimitiveType primitive, Transform parent, Material material, Vector3 position, Vector3 scale)
        {
            var part = GameObject.CreatePrimitive(primitive);
            part.transform.SetParent(parent, false);
            part.transform.localPosition = position;
            part.transform.localScale = scale;
            part.GetComponent<Renderer>().sharedMaterial = material;
            Destroy(part.GetComponent<Collider>());
            return part.transform;
        }

        T Own<T>(T asset) where T : Object
        {
            generatedAssets.Add(asset);
            return asset;
        }

        void OnDestroy()
        {
            if (hudLabel != null)
                hudLabel.font = null;
            if (hudRoot)
                Destroy(hudRoot.gameObject);
            foreach (var asset in generatedAssets)
                Destroy(asset);
        }
    }
}
