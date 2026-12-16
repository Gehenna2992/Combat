using System;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatPreview
    {
        CombatEnemyDefinition enemyDefinition;
        CombatActionSet enemyPlayerSet;
        CombatLocomotionController enemyLocomotion;
        public CombatEnemyBrain EnemyBrain { get; private set; }
        public CombatEnemyDefinition EnemyDefinition => enemyDefinition;

        public void ConfigureEnemy(CombatEnemyDefinition definition, CombatActionSet playerSet,
            GameObject model, float targetDistance, float targetFacingDegrees = 180)
            => ConfigureEnemy(definition, playerSet, model, model, targetDistance, targetFacingDegrees);

        internal void ConfigureEnemy(CombatEnemyDefinition definition, CombatActionSet playerSet,
            GameObject playerModel, GameObject enemyModel, float targetDistance, float targetFacingDegrees = 180)
        {
            if (!definition || !definition.actionSet) throw new ArgumentException("请选择敌人及其动作集");
            Configure(definition.actionSet, playerModel, enemyModel, targetDistance, targetFacingDegrees);
            enemyDefinition = definition;
            enemyPlayerSet = playerSet ? playerSet : definition.actionSet;
            player.name = "试打玩家";
            target.name = "敌人";
        }

        public void BeginEnemy(CombatAction playerAction = null)
        {
            if (renderer == null || !enemyDefinition) throw new InvalidOperationException("请先配置敌人预览");
            var errors = CombatEnemyValidation.Validate(enemyDefinition);
            if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
            var playerErrors = CombatValidation.Validate(enemyPlayerSet);
            if (playerErrors.Count > 0) throw new ArgumentException(string.Join("\n", playerErrors));
            ClearMovementExitPreview();
            ClearPresentation();
            StopEnemyBrain();
            World?.Dispose();
            World = new CombatSandbox(enemyPlayerSet, enemyDefinition.actionSet, distance, enemyDefinition.initialHealth);
            EnableExecutionDiagnostics();
            World.target.rotation = Quaternion.Euler(0, targetFacing, 0);
            World.target.runner.SetResource(enemyDefinition.initialResource);
            var world = World;
            EnemyBrain = new CombatEnemyBrain(enemyDefinition, world.target.runner, world.player.runner,
                () => world.target.position, () => world.player.position,
                () => world.target.rotation, () => world.player.rotation);
            EnemyBrain.RuntimeDiagnostics.Enabled = true;
            transition = null; TransitionPlaying = false;
            sourcePath.SetActive(false); targetPath.SetActive(false);
            playerAnimation.Dispose(); targetAnimation.Dispose();
            playerAnimation = new CombatAnimationDriver(player.GetComponentInChildren<Animator>());
            var animator = target.GetComponentInChildren<Animator>();
            var profile = enemyDefinition.actionSet.locomotionProfile;
            var idle = animator && profile && profile.controller && profile.control?.enabled == true && EnemyBrain.UsesFollowMovement
                ? profile.states?.Find(state => state?.role == CombatLocomotionStateRole.Idle && state.IsValidated(profile)) : null;
            if (idle != null) animator.runtimeAnimatorController = profile.controller;
            targetAnimation = new CombatAnimationDriver(animator);
            if (idle != null && targetAnimation.TryPlayLocomotionState(profile, idle.id, 0, out _))
            {
                var runner = World.target.runner;
                enemyLocomotion = new CombatLocomotionController(profile, targetAnimation);
                var controller = enemyLocomotion;
                runner.Started += _ => controller.ActionStarted();
                runner.Ended += (instance, reason) => controller.ActionEnded(instance.Definition.id, reason);
            }
            BindPreviewAnimations();
            BindHitSamplers();
            World.RefreshTargets();
            BindPresentation();
            World.ResolvedContact += OnEnemyContact;
            if (playerAction != null)
                World.player.runner.Request(new CombatActionRequest { actionId = playerAction.id,
                    source = CombatActionRequestSource.Preview, policy = CombatActionRequestPolicy.RespectInterruptWindows });
            Simulating = true; Cursor = 0; contactSphere.SetActive(false);
            player.transform.SetPositionAndRotation(World.player.position + actorOffset, World.player.rotation);
            target.transform.SetPositionAndRotation(World.target.position + actorOffset, World.target.rotation);
            EnemyBrain.Tick(0);
            presentationAudio?.SetPaused(false);FlushPresentation();
        }

        void OnEnemyContact(CombatSandbox.Actor attacker, CombatSandbox.Actor defender, CombatHitResult hit)
        {
            if (World == null || EnemyBrain == null) return;
            EnemyBrain.NotifyContact(hit, ReferenceEquals(attacker, World.target));
        }

        public bool TryEnemyPlayerAction(string actionId, out string reason)
        {
            if (!enemyDefinition || World == null) { reason = "请先开始敌人试打"; return false; }
            var result = World.player.runner.Request(new CombatActionRequest { actionId = actionId,
                source = CombatActionRequestSource.Preview, policy = CombatActionRequestPolicy.RespectInterruptWindows });
            reason = result.Reason;
            return result.Accepted;
        }

        public void SetEnemySimulationDistance(float value)
        {
            if (!enemyDefinition || !CombatValidation.Finite(value)) return;
            distance = Mathf.Clamp(value, 0, 50);
            if (World != null)
            {
                var axis = World.target.position - World.player.position; axis.y = 0;
                if (axis.sqrMagnitude < .000001f) axis = Vector3.forward;
                World.target.position = World.player.position + axis.normalized * distance;
                target.transform.SetPositionAndRotation(World.target.position + actorOffset, World.target.rotation);
            }
            else if (target) target.transform.position = PreviewTargetBase + actorOffset;
        }

        public void SetEnemyHealth(float value)
        {
            if (EnemyBrain == null || World == null || !CombatValidation.Finite(value)) return;
            World.target.health = Mathf.Max(0, value);
        }

        public void SetEnemyResource(float value)
        {
            if (EnemyBrain == null || World == null || !CombatValidation.Finite(value)) return;
            World.target.runner.SetResource(Mathf.Max(0, value));
        }

        public bool SetEnemyBlackboard(string key, float value)
        {
            if (EnemyBrain == null || string.IsNullOrWhiteSpace(key) || !CombatValidation.Finite(value)) return false;
            return EnemyBrain.SetBlackboard(key, value);
        }

        void SeekEnemyPose(CombatAction action, float time, CombatEffectCue selectedEffect)
        {
            if (renderer == null || action == null || !CombatValidation.Finite(action.duration) || action.duration <= 0) return;
            ResetEnemyPlayerPose();
            StopEnemyBrain(); World?.Dispose(); World = null; Simulating = false;
            transition = null; TransitionPlaying = false; pose = action;
            Cursor = CombatValidation.Finite(time) && CombatValidation.Finite(action.duration)
                ? Mathf.Clamp(time, 0, Mathf.Max(0, action.duration)) : 0;
            var motion = CombatMotion.Sample(action, Cursor);
            motion = EnemyPreviewMotion(motion);
            player.transform.SetPositionAndRotation(actorOffset, Quaternion.identity);
            target.transform.SetPositionAndRotation(motion.position + actorOffset, motion.rotation);
            targetAnimation.Seek(action, Cursor); contactSphere.SetActive(false);
            Range(action, Cursor, target.transform);
            SetPath(targetPath, ref targetPathMesh, t => EnemyPreviewMotion(CombatMotion.Sample(action, t * action.duration)));
            sourcePath.SetActive(false);
            SeekPresentation(action, Cursor, target, targetAnimation, selectedEffect);
        }

        CombatMotionPose EnemyPreviewMotion(CombatMotionPose sample)
        {
            if (!enemyDefinition) return sample;
            return new CombatMotionPose(PreviewTargetBase + Quaternion.Euler(0, targetFacing, 0) * sample.position,
                targetFacing + sample.yaw);
        }

        void ResetEnemyPlayerPose()
        {
            if (!enemyDefinition || World == null || !player) return;
            playerAnimation?.Dispose();
            playerAnimation = new CombatAnimationDriver(player.GetComponentInChildren<Animator>());
        }

        void DrawEnemyActorLabels(Rect rect)
        {
            if (!enemyDefinition) return;
            bool showPlayer = TryActorLabelRect(rect, player, out var playerLabel);
            bool showTarget = TryActorLabelRect(rect, target, out var targetLabel);
            if (showPlayer && showTarget) SeparateActorLabelRects(rect, ref playerLabel, ref targetLabel);
            if (showPlayer) DrawActorLabel(playerLabel, "试打玩家", new Color(.4f, .75f, 1));
            if (showTarget) DrawActorLabel(targetLabel, "敌人", new Color(1, .65f, .35f));
        }

        bool TryActorLabelRect(Rect rect, GameObject actor, out Rect label)
        {
            label = default;
            if (!actor || rect.width <= 0 || rect.height <= 0) return false;
            var bounds = BoundsFor(actor);
            var point = renderer.camera.WorldToViewportPoint(bounds.center + Vector3.up * (bounds.extents.y + .15f));
            if (point.z <= 0 || point.x < 0 || point.x > 1 || point.y < 0 || point.y > 1) return false;
            label = ClampActorLabelRect(rect,
                new Rect(rect.x + point.x * rect.width - 37, rect.y + (1 - point.y) * rect.height - 10, 74, 20));
            return true;
        }

        internal static void SeparateActorLabelRects(Rect viewport, ref Rect first, ref Rect second)
        {
            first = ClampActorLabelRect(viewport, first);
            second = ClampActorLabelRect(viewport, second);
            if (!first.Overlaps(second)) return;
            const float gap = 4;
            float pairWidth = first.width + second.width + gap;
            if (pairWidth <= viewport.width)
            {
                bool firstOnLeft = first.center.x <= second.center.x;
                float left = Mathf.Clamp((first.center.x + second.center.x - pairWidth) * .5f,
                    viewport.xMin, viewport.xMax - pairWidth);
                first.x = firstOnLeft ? left : left + second.width + gap;
                second.x = firstOnLeft ? left + first.width + gap : left;
                return;
            }

            // Narrow previews use two rows; even a very small viewport retains both labels inside it.
            bool firstOnTop = first.center.y <= second.center.y;
            float rowGap = Mathf.Min(gap, Mathf.Max(0, viewport.height / 3));
            float heightLimit = Mathf.Max(0, (viewport.height - rowGap) * .5f);
            first.height = Mathf.Min(first.height, heightLimit);
            second.height = Mathf.Min(second.height, heightLimit);
            float pairHeight = first.height + second.height + rowGap;
            float top = Mathf.Clamp((first.center.y + second.center.y - pairHeight) * .5f,
                viewport.yMin, viewport.yMax - pairHeight);
            first.y = firstOnTop ? top : top + second.height + rowGap;
            second.y = firstOnTop ? top + first.height + rowGap : top;
        }

        static Rect ClampActorLabelRect(Rect viewport, Rect label)
        {
            label.width = Mathf.Min(label.width, Mathf.Max(0, viewport.width));
            label.height = Mathf.Min(label.height, Mathf.Max(0, viewport.height));
            label.x = Mathf.Clamp(label.x, viewport.xMin, viewport.xMax - label.width);
            label.y = Mathf.Clamp(label.y, viewport.yMin, viewport.yMax - label.height);
            return label;
        }

        void DrawActorLabel(Rect label, string text, Color color)
        {
            EditorGUI.DrawRect(label, new Color(.04f, .06f, .08f, .8f));
            var style = new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter };
            style.normal.textColor = color;
            GUI.Label(label, text, style);
        }

        void StopEnemyBrain()
        {
            enemyLocomotion = null;
            if (World != null) World.ResolvedContact -= OnEnemyContact;
            EnemyBrain?.Dispose(); EnemyBrain = null;
        }

        void ClearEnemyPreview()
        { StopEnemyBrain(); enemyDefinition = null; enemyPlayerSet = null; }
    }
}
