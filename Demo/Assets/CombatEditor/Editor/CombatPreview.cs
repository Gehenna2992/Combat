using System;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatPreview : IDisposable
    {
        PreviewRenderUtility renderer;
        const float NavigationFieldOfView=35;
        internal const float DefaultGroundSize=24;
        CombatStageLighting.Environment lightingEnvironment;
        GameObject player, target, floor, hitSphere, contactSphere;
        CombatAnimationDriver playerAnimation, targetAnimation;
        float playerAnimationAdvancedDelta, targetAnimationAdvancedDelta;
        Material actorMaterial, targetMaterial, rangeMaterial, floorMaterial;
        Mesh rangeMesh;
        GameObject sourcePath, targetPath;
        Mesh sourcePathMesh, targetPathMesh;
        Material sourcePathMaterial, targetPathMaterial;
        CombatTransitionPreview transition;
        float transitionCursor;
        public CombatTransitionPreview Transition => transition;
        internal bool HasTransitionPreview => transition != null || HasMovementExitPreview;
        internal float TransitionDuration => transition?.Duration ?? MovementExitDuration;
        public float TransitionCursor => transitionCursor;
        public bool TransitionPlaying { get; private set; }
        public bool ShowTrajectory { get; set; } = true;
        public bool ShowCameraShot { get; set; }
        internal CombatCameraShot PreviewedCameraShot { get; set; }
        public CombatSandbox World { get; private set; }
        public bool Simulating { get; private set; }
        public float Cursor { get; private set; }
        CombatActionSet set;
        CombatAction pose;
        float distance=1.5f;
        float targetFacing=180;
        float lightIntensity=1;
        float groundSize=DefaultGroundSize;
        Vector3 actorOffset;
        Vector3 PreviewTargetBase => Vector3.forward * distance;
        public float LightIntensity
        {
            get=>lightIntensity;
            set { lightIntensity=CombatPreviewLighting.Normalize(value);ApplyLighting(); }
        }
        public float TargetFacingDegrees => targetFacing;
        readonly CombatPreviewCamera view;
        CombatPreviewCamera shotPlacementView;
        CombatPreviewCamera NavigationView => shotPlacementView ?? view;
        float NavigationFov => PlacingCameraShot ? ShotPlacementFov : NavigationFieldOfView;
        GameObject CameraShotActor => enemyDefinition ? target : player;
        internal bool PlacingCameraShot => shotPlacementView != null;
        internal bool PlacementUsesGameplayCamera { get; set; }
        CombatCameraShot.GameplayView GameplayPreview => CombatCameraShot.GameplayView.Preview(set ? set.cameraProfile : null);
        internal float ShotPlacementFov { get; set; }
        internal Func<Action<Vector3, Vector3>> BeginCameraShotDrag { get; set; }
        Action<Vector3, Vector3> applyCameraShotDrag;
        internal bool DraggingCameraShot => applyCameraShotDrag != null;
        enum Navigation { None, Look, Orbit, Pan, Zoom }
        [Flags] enum FlightKeys { None=0, Forward=1, Back=2, Left=4, Right=8, Down=16, Up=32, Fast=64 }
        Navigation navigation;
        FlightKeys flightKeys;
        int capturedControl, capturedButton;
        EditorWindow navigationWindow;
        double lastNavigationUpdate;
        float viewportAspect=1.5f;
        public CombatPreviewCamera View => view;
        public event Action ViewChanged;
        public CombatPreview(CombatPreviewCamera view=null) { this.view=view??new CombatPreviewCamera(); }
        public void Configure(CombatActionSet value, GameObject model, float targetDistance, float targetFacingDegrees=180)
            => Configure(value,model,model,targetDistance,targetFacingDegrees);

        internal void Configure(CombatActionSet value,GameObject playerModel,GameObject enemyModel,float targetDistance,float targetFacingDegrees=180)
        {
            Dispose();set=value;distance=targetDistance;targetFacing=NormalizeTargetFacing(targetFacingDegrees,targetFacing);
            view.Initialize(actorOffset+new Vector3(0,.9f,distance*.5f));
            renderer=new PreviewRenderUtility();renderer.cameraFieldOfView=NavigationFieldOfView;
            CombatStageLighting.ConfigureCamera(renderer.camera);
            lightingEnvironment=CombatStageLighting.CreateEnvironment(immediateCleanup:true);
            if(lightingEnvironment!=null)renderer.AddSingleGO(lightingEnvironment.Root);
            ApplyLighting();renderer.ambientColor=CombatStageLighting.Ambient;
            actorMaterial=Material(CombatStageLighting.Player);targetMaterial=Material(CombatStageLighting.Target);
            rangeMaterial=Material(new Color(1,.18f,.12f),true);floorMaterial=Material(CombatStageLighting.Floor);
            player=Actor("攻击方",playerModel,actorMaterial);target=Actor("受击方",enemyModel,targetMaterial);
            player.transform.position=actorOffset;
            target.transform.position=PreviewTargetBase+actorOffset;target.transform.rotation=Quaternion.Euler(0,targetFacing,0);
            floor=GameObject.CreatePrimitive(PrimitiveType.Cube);floor.name="验证地面";floor.transform.position=new Vector3(0,-.05f,1);
            floor.transform.localScale=new Vector3(groundSize,.1f,groundSize);floor.GetComponent<Renderer>().sharedMaterial=floorMaterial;RemoveCollider(floor);renderer.AddSingleGO(floor);
            hitSphere=new GameObject("命中范围线框");rangeMesh=WireSphere();hitSphere.AddComponent<MeshFilter>().sharedMesh=rangeMesh;hitSphere.AddComponent<MeshRenderer>().sharedMaterial=rangeMaterial;
            renderer.AddSingleGO(hitSphere);hitSphere.SetActive(false);
            contactSphere=GameObject.CreatePrimitive(PrimitiveType.Sphere);RemoveCollider(contactSphere);contactSphere.transform.localScale=Vector3.one*.08f;
            contactSphere.GetComponent<Renderer>().sharedMaterial=rangeMaterial;renderer.AddSingleGO(contactSphere);contactSphere.SetActive(false);
            sourcePathMaterial=Material(new Color(.25f,.85f,.8f),true);targetPathMaterial=Material(new Color(1,.7f,.3f),true);
            sourcePath=PathObject("源动作轨迹",sourcePathMaterial);targetPath=PathObject("目标动作轨迹",targetPathMaterial);
            sourcePath.transform.position=actorOffset;targetPath.transform.position=actorOffset;
            InitializePresentation();
            InitializeHitPreview();
            playerAnimation=new CombatAnimationDriver(player.GetComponentInChildren<Animator>());
            targetAnimation=new CombatAnimationDriver(target.GetComponentInChildren<Animator>());
        }
        internal static float NormalizeGroundSize(float value) =>
            CombatValidation.Finite(value) ? Mathf.Max(.1f,value) : DefaultGroundSize;

        internal void SetGroundSize(float value)
        {
            groundSize=NormalizeGroundSize(value);
            if(floor)floor.transform.localScale=new Vector3(groundSize,.1f,groundSize);
        }

        internal void SetActorOffset(Vector3 value)
        {
            // Keep the sandbox and authored motion in their original coordinate system.
            var delta=value-actorOffset;
            if(!Finite(delta)||value.Equals(actorOffset))return;
            actorOffset=value;
            if(renderer==null)return;
            player.transform.position+=delta;target.transform.position+=delta;
            sourcePath.transform.position=value;targetPath.transform.position=value;
            if(contactSphere.activeSelf)contactSphere.transform.position+=delta;
            if(shotPlacementView!=null)
                shotPlacementView.SetFraming(shotPlacementView.Position+delta,shotPlacementView.Rotation,shotPlacementView.Distance);
            OffsetPresentation(delta);
        }
        public static float NormalizeTargetFacing(float degrees,float fallback=180)
        {
            if(!CombatValidation.Finite(degrees))degrees=CombatValidation.Finite(fallback)?fallback:180;
            float normalized=degrees%360;if(normalized<0)normalized+=360;
            return normalized>=360?0:normalized;
        }
        public void SetTargetFacing(float degrees)
        {
            if(enemyDefinition)EndCameraShotPlacement();
            targetFacing=NormalizeTargetFacing(degrees,targetFacing);
            var rotation=Quaternion.Euler(0,targetFacing,0);
            if(target)target.transform.rotation=rotation;
            if(World!=null)World.target.rotation=rotation;
        }
        GameObject Actor(string name,GameObject model,Material material)
        {
            var root=new GameObject(name);
            root.SetActive(false);renderer.AddSingleGO(root);
            GameObject visual;
            if(model)
            {
                visual=UnityEngine.Object.Instantiate(model,root.transform,false);
                // Preview uses visual resources only; scene gameplay scripts must never run here.
                foreach(var script in visual.GetComponentsInChildren<MonoBehaviour>(true)) UnityEngine.Object.DestroyImmediate(script);
                foreach(var collider in visual.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(collider);
                foreach(var source in visual.GetComponentsInChildren<AudioSource>(true)) UnityEngine.Object.DestroyImmediate(source);
                foreach(var listener in visual.GetComponentsInChildren<AudioListener>(true)) UnityEngine.Object.DestroyImmediate(listener);
                foreach(var body in visual.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(body);
                foreach(var camera in visual.GetComponentsInChildren<Camera>(true)) camera.enabled=false;
            }
            else
            {
                visual=GameObject.CreatePrimitive(PrimitiveType.Capsule);RemoveCollider(visual);visual.transform.position=Vector3.up*.9f;
                visual.transform.localScale=new Vector3(.7f,.9f,.7f);visual.GetComponent<Renderer>().sharedMaterial=material;
            }
            visual.transform.SetParent(root.transform,false);
            var animator=visual.GetComponentInChildren<Animator>();
            // The sample idle is authored for the sample avatar, not for arbitrary imported rigs.
            // Editor updates can evaluate several poses within one engine frame. Refresh
            // skinning for every preview render instead of reusing that frame's old matrices.
            foreach(var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                skin.forceMatrixRecalculationPerRender=true;
            foreach(var item in root.GetComponentsInChildren<Transform>(true)) item.gameObject.hideFlags=HideFlags.HideAndDontSave;
            root.SetActive(true);return root;
        }
        static void RemoveCollider(GameObject obj) { var collider=obj.GetComponent<Collider>();if(collider)UnityEngine.Object.DestroyImmediate(collider); }
        void ApplyLighting()
        {
            if(renderer==null)return;
            CombatStageLighting.Apply(renderer.lights[0],renderer.lights[1],lightIntensity);
        }
        static void ConfigureLight(Light light,float intensity)
        {
            CombatStageLighting.ConfigureLight(light,intensity);
        }
        static bool IsHdrp => UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline && UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.GetType().Name.Contains("HDRenderPipeline");
        static Material Material(Color color,bool unlit=false)
        {
            bool srp=UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            var shader=Shader.Find(IsHdrp?(unlit?"HDRP/Unlit":"HDRP/Lit"):srp?(unlit?"Universal Render Pipeline/Unlit":"Universal Render Pipeline/Lit"):(unlit?"Unlit/Color":"Standard")) ?? Shader.Find("Standard") ?? Shader.Find("Hidden/Internal-Colored");
            var material=new Material(shader){hideFlags=HideFlags.HideAndDontSave};material.color=color;
            if(material.HasProperty("_BaseColor"))material.SetColor("_BaseColor",color);if(material.HasProperty("_UnlitColor"))material.SetColor("_UnlitColor",color);return material;
        }
        static Mesh WireSphere()
        {
            const int segments=64;var vertices=new Vector3[segments*3];var indices=new int[segments*6];
            for(int plane=0;plane<3;plane++)for(int i=0;i<segments;i++)
            {
                float angle=i*Mathf.PI*2/segments;float x=Mathf.Cos(angle)*.5f,y=Mathf.Sin(angle)*.5f;
                vertices[plane*segments+i]=plane==0?new Vector3(x,y,0):plane==1?new Vector3(x,0,y):new Vector3(0,x,y);
                int index=(plane*segments+i)*2;indices[index]=plane*segments+i;indices[index+1]=plane*segments+(i+1)%segments;
            }
            var mesh=new Mesh{hideFlags=HideFlags.HideAndDontSave};mesh.vertices=vertices;mesh.SetIndices(indices,MeshTopology.Lines,0);return mesh;
        }
        public void Seek(CombatAction action,float time,CombatEffectCue selectedEffect=null)
        {
            if(action==null||!CombatValidation.Finite(action.duration)||action.duration<=0)return;
            if(PlacingCameraShot && (pose!=action || Cursor!=time)) EndCameraShotPlacement();
            ClearMovementExitPreview();
            ClearPresentation();
            if(enemyDefinition){SeekEnemyPose(action,time,selectedEffect);return;}
            if(renderer==null||action==null)return;Simulating=false;pose=action;
            Cursor=CombatValidation.Finite(time)&&CombatValidation.Finite(action.duration)?Mathf.Clamp(time,0,Mathf.Max(0,action.duration)):0;
            transition=null;TransitionPlaying=false;
            World?.Dispose();World=null;
            var motion=CombatMotion.Sample(action,Cursor);
            player.transform.SetPositionAndRotation(motion.position+actorOffset,motion.rotation);
            target.transform.SetPositionAndRotation(PreviewTargetBase+actorOffset,Quaternion.Euler(0,targetFacing,0));
            playerAnimation.Seek(action,Cursor);contactSphere.SetActive(false);Range(action,Cursor);
            SetPath(sourcePath,ref sourcePathMesh,t=>CombatMotion.Sample(action,t*action.duration));
            targetPath.SetActive(false);
            SeekPresentation(action,Cursor,player,playerAnimation,selectedEffect);
        }
        GameObject PathObject(string name,Material material)
        {
            var obj=new GameObject(name){hideFlags=HideFlags.HideAndDontSave};
            obj.AddComponent<MeshFilter>();obj.AddComponent<MeshRenderer>().sharedMaterial=material;
            renderer.AddSingleGO(obj);return obj;
        }
        static void SetPath(GameObject obj,ref Mesh mesh,Func<float,CombatMotionPose> sample)
        {
            if(mesh)UnityEngine.Object.DestroyImmediate(mesh);
            const int count=65;
            var samples=new CombatMotionPose[count];
            var points=new System.Collections.Generic.List<Vector3>();var indices=new System.Collections.Generic.List<int>();
            for(int i=0;i<count;i++)
            {
                var pose=samples[i]=sample((float)i/(count-1));points.Add(pose.position+Vector3.up*.025f);
                if(i>0){indices.Add(i-1);indices.Add(i);}
            }
            for(int i=0;i<count;i+=8)
            {
                var pose=samples[i];int n=points.Count;
                var start=pose.position+Vector3.up*.025f;var tip=start+pose.rotation*Vector3.forward*.18f;
                points.Add(start);points.Add(tip);points.Add(tip+pose.rotation*new Vector3(-.045f,0,-.06f));points.Add(tip+pose.rotation*new Vector3(.045f,0,-.06f));
                indices.AddRange(new[]{n,n+1,n+1,n+2,n+1,n+3});
            }
            mesh=new Mesh{hideFlags=HideFlags.HideAndDontSave};mesh.SetVertices(points);mesh.SetIndices(indices.ToArray(),MeshTopology.Lines,0);
            obj.GetComponent<MeshFilter>().sharedMesh=mesh;obj.SetActive(true);
        }
        public void SetTransition(CombatTransitionPreview value,float time=0)
        {
            ClearMovementExitPreview();
            ClearPresentation();
            ResetEnemyPlayerPose();
            StopEnemyBrain();
            World?.Dispose();World=null;Simulating=false;TransitionPlaying=false;transition=value;
            if(value==null||renderer==null)return;
            pose=null;
            SetPath(sourcePath,ref sourcePathMesh,t=>EnemyPreviewMotion(value.Motion(t*value.CutSeconds)));
            SetPath(targetPath,ref targetPathMesh,t=>EnemyPreviewMotion(value.Motion(value.CutSeconds+t*(value.Duration-value.CutSeconds))));
            SeekTransition(time);
        }
        public void SeekTransition(float time)
        {
            if(auditionVictim)StopFeedbackAudition();
            if(HasMovementExitPreview){SeekMovementExitPreview(time,out _);return;}
            if(renderer==null||transition==null)return;
            transitionCursor=Mathf.Clamp(time,0,transition.Duration);
            var motion=EnemyPreviewMotion(transition.Motion(transitionCursor));
            var animation=enemyDefinition?targetAnimation:playerAnimation;
            if(enemyDefinition)
            {target.transform.SetPositionAndRotation(motion.position+actorOffset,motion.rotation);player.transform.SetPositionAndRotation(actorOffset,Quaternion.identity);}
            else
            {player.transform.SetPositionAndRotation(motion.position+actorOffset,motion.rotation);target.transform.SetPositionAndRotation(PreviewTargetBase+actorOffset,Quaternion.Euler(0,targetFacing,0));}
            if(transitionCursor<transition.CutSeconds)
            {Cursor=transition.SourceTime(transitionCursor);animation.Seek(transition.Source,Cursor);}
            else
            {
                Cursor=transition.TargetTime(transitionCursor);
                animation.SeekBlend(transition.Source,transition.SourceCut,transition.Target,transition.TargetStart,
                    transitionCursor-transition.CutSeconds,transition.Transition.blendSeconds,transition.Transition.blendCurve);
            }
            HideHitRanges();contactSphere.SetActive(false);
        }
        public void PlayTransition()
        {
            if(!HasTransitionPreview)return;
            if(auditionVictim)StopFeedbackAudition();
            if(transitionCursor>=TransitionDuration)SeekTransition(0);
            TransitionPlaying=HasTransitionPreview;
        }
        public void PauseTransition()=>TransitionPlaying=false;
        public void TickTransition(float delta)
        {
            if(!TransitionPlaying||!HasTransitionPreview)return;
            if(HasMovementExitPreview)AdvanceMovementExitPreview(Mathf.Min(TransitionDuration,transitionCursor+delta),out _);
            else SeekTransition(transitionCursor+delta);
            if(transitionCursor>=TransitionDuration)TransitionPlaying=false;
        }
        public void Begin(CombatAction action)
        {
            if(enemyDefinition){BeginEnemy();return;}
            ClearMovementExitPreview();
            ClearPresentation();
            transition=null;TransitionPlaying=false;sourcePath.SetActive(false);targetPath.SetActive(false);
            World?.Dispose();World=new CombatSandbox(set,distance);
            EnableExecutionDiagnostics();
            player.transform.SetPositionAndRotation(World.player.position+actorOffset,World.player.rotation);
            World.target.rotation=Quaternion.Euler(0,targetFacing,0);target.transform.SetPositionAndRotation(World.target.position+actorOffset,World.target.rotation);
            playerAnimation.Dispose();targetAnimation.Dispose();
            playerAnimation=new CombatAnimationDriver(player.GetComponentInChildren<Animator>());
            targetAnimation=new CombatAnimationDriver(target.GetComponentInChildren<Animator>());
            BindPreviewAnimations();
            BindHitSamplers();
            World.RefreshTargets();
            BindPresentation();
            if(action.sustain?.enabled==true)
            {
                World.player.runner.Inputs.Press(action.sustain.inputKey,World.player.runner.InputTime);
                if(action.sustain.mode==CombatSustainMode.RepeatPress)World.player.runner.Inputs.Release(action.sustain.inputKey,World.player.runner.InputTime);
            }
            World.player.runner.Request(action.id,out _);Simulating=true;Cursor=0;contactSphere.SetActive(false);
            presentationAudio?.SetPaused(false);FlushPresentation();
        }
        void EnableExecutionDiagnostics()
        {
            World.player.runner.DetailedDiagnosticsEnabled=true;
            World.target.runner.DetailedDiagnosticsEnabled=true;
        }
        void BindPreviewAnimations()
        {
            BindPreviewAnimation(World.player, player, playerAnimation, true);
            BindPreviewAnimation(World.target, target, targetAnimation, false);
        }
        void BindPreviewAnimation(CombatSandbox.Actor actor, GameObject source, CombatAnimationDriver animation, bool isPlayer)
        {
            actor.runner.Started += animation.Play;
            actor.runner.Ended += (instance, reason) => EndPreviewAnimation(animation, instance, reason);
            actor.runner.Motion += (instance, delta, turn) =>
            {
                source.transform.SetPositionAndRotation(actor.position+actorOffset,actor.rotation);
                float seconds = actor.runner.MotionSampleDelta;
                animation.Evaluate(seconds, instance);
                if(isPlayer) playerAnimationAdvancedDelta += seconds; else targetAnimationAdvancedDelta += seconds;
            };
        }
        static void EndPreviewAnimation(CombatAnimationDriver animation, CombatActionInstance instance, string reason)
        {
            animation.Evaluate(0, instance);
            // Without a locomotion controller there is no authored pose to return to.
            // Keep the complete mixed pose; FinishPreviewAnimation also freezes its clocks.
            if(animation.HasController) animation.End(instance, reason);
        }
        static void FinishPreviewAnimation(CombatAnimationDriver animation, CombatActionRunner runner, float advancedDelta)
        {
            float remainder = Mathf.Max(0, runner.LastActionDelta - advancedDelta);
            if (animation.EvaluateDeath(runner, remainder)) return;
            if(runner.Current == null) { if(animation.HasController) animation.Evaluate(remainder); }
            else { animation.Evaluate(0, runner.Current); animation.AdvanceControllerClock(remainder); }
        }
        public void Tick(float delta)
        {
            if(!Simulating||World==null)return;
            playerAnimationAdvancedDelta = targetAnimationAdvancedDelta = 0;
            playerHitSampler?.BeginTick(); targetHitSampler?.BeginTick();
            EnemyBrain?.Tick(delta);
            bool enemyBusy = World.target.runner.Current != null;
            World.Tick(delta);FinishHitSampling();
            FinishPreviewAnimation(playerAnimation,World.player.runner,playerAnimationAdvancedDelta);
            FinishPreviewAnimation(targetAnimation,World.target.runner,targetAnimationAdvancedDelta);
            if (EnemyBrain?.UsesFollowMovement == true)
            {
                var enemy = World.target;
                EnemyBrain.TickFollowMovement(enemyLocomotion, enemy.position, enemy.rotation.eulerAngles.y,
                    Mathf.Max(0, enemy.runner.LastActionDelta - targetAnimationAdvancedDelta), true, enemyBusy, out var step, out var yaw);
                enemy.position += step;
                enemy.rotation = Quaternion.Euler(0, yaw, 0) * enemy.rotation;
            }
            player.transform.SetPositionAndRotation(World.player.position+actorOffset,World.player.rotation);target.transform.SetPositionAndRotation(World.target.position+actorOffset,World.target.rotation);
            var current=enemyDefinition?World.target.runner.Current:World.player.runner.Current;
            if(current!=null) { Cursor=current.Time;Range(current.Definition,Cursor,enemyDefinition?target.transform:player.transform); }else HideHitRanges();
            if(World.LastHit.HasValue){contactSphere.SetActive(true);contactSphere.transform.position=World.LastHit.Value.point+actorOffset;}
            TickPresentation(delta);
        }
        public void Pause() { Simulating=false;presentationAudio?.SetPaused(true); }
        public void Resume()
        {
            if(World==null)return;
            if(auditionVictim)StopFeedbackAudition();
            Simulating=true;presentationAudio?.SetPaused(false);
        }
        void Range(CombatAction action,float time,Transform source=null)
        {
            source=source?source:player.transform;
            UpdateHitRanges(action,time,source);
        }
        public void Draw(Rect rect)
        {
            if(renderer==null||rect.width<1||rect.height<1){CancelNavigation();CancelEffectHandle();CancelHitSizeHandle();return;}
            viewportAspect=rect.width/rect.height;
            bool framingShot=TryGetShotFraming(out var cameraPose,out var fieldOfView,out var viewDistance);
            if(framingShot)CancelInteraction();
            HandleNavigation(rect,framingShot);
            bool cameraView=framingShot||PlacingCameraShot;
            PositionCamera(framingShot,cameraPose,fieldOfView,viewDistance);
            renderer.camera.aspect=viewportAspect;
            SyncHitHandleCue();
            if(Event.current.type==EventType.Repaint)
            {
                if(cameraView)HideHitRanges();else RefreshHitRanges();
                if(sourcePath)sourcePath.GetComponent<MeshRenderer>().enabled=ShowTrajectory&&!cameraView;
                if(targetPath)targetPath.GetComponent<MeshRenderer>().enabled=ShowTrajectory&&!cameraView;
                renderer.BeginPreview(rect,GUIStyle.none);
                PreparePresentationTrails();
                renderer.Render(true);var texture=renderer.EndPreview();GUI.DrawTexture(rect,texture,ScaleMode.StretchToFill,false);
                if(!cameraView)DrawEnemyActorLabels(rect);
            }
            if(cameraView)return;
            DrawEffectHandles(rect);
            DrawHitSizeHandles(rect);
            DrawTargetingOverlay(rect);
            if(Event.current.type==EventType.Repaint)DrawHitHint(rect);
        }
        void HandleNavigation(Rect rect,bool framingShot)
        {
            int control=GUIUtility.GetControlID("战斗预览视角".GetHashCode(),FocusType.Keyboard,rect);
            var evt=Event.current;
            if(capturedControl!=0&&GUIUtility.hotControl!=capturedControl)
                CancelNavigation();
            if(PlacingCameraShot && PlacementUsesGameplayCamera)return;
            if(framingShot&&(evt.type!=EventType.MouseDown||evt.button!=1||evt.alt))return;
            switch(evt.GetTypeForControl(control))
            {
                case EventType.MouseDown:
                    if(!rect.Contains(evt.mousePosition)||GUIUtility.hotControl!=0)return;
                    var gesture=evt.button==2?Navigation.Pan:
                        evt.button==1?(evt.alt?Navigation.Zoom:Navigation.Look):
                        evt.button==0&&evt.alt?Navigation.Orbit:Navigation.None;
                    if(gesture==Navigation.Look&&!PlacingCameraShot)
                        applyCameraShotDrag=BeginCameraShotDrag?.Invoke();
                    if(framingShot&&!DraggingCameraShot)return;
                    GUIUtility.keyboardControl=control;
                    if(gesture==Navigation.None)return;
                    navigation=gesture;capturedControl=control;capturedButton=evt.button;
                    flightKeys=evt.shift?FlightKeys.Fast:FlightKeys.None;
                    navigationWindow=EditorWindow.focusedWindow;lastNavigationUpdate=EditorApplication.timeSinceStartup;
                    EditorApplication.update-=UpdateNavigation;EditorApplication.update+=UpdateNavigation;
                    if(navigation==Navigation.Look)EditorGUIUtility.SetWantsMouseJumping(1);
                    GUIUtility.hotControl=control;evt.Use();ViewChanged?.Invoke();break;
                case EventType.MouseDrag:
                    if(capturedControl!=control||GUIUtility.hotControl!=control)return;
                    if(navigation==Navigation.Look)NavigationView.Look(evt.delta);
                    else if(navigation==Navigation.Orbit)NavigationView.Orbit(evt.delta);
                    else if(navigation==Navigation.Pan)NavigationView.Pan(evt.delta,rect.height,NavigationFov);
                    else if(navigation==Navigation.Zoom)NavigationView.Zoom(evt.delta.y);
                    evt.Use();ViewChanged?.Invoke();break;
                case EventType.MouseUp:
                    if(capturedControl!=control||evt.button!=capturedButton)return;
                    FinishNavigation(true);evt.Use();ViewChanged?.Invoke();break;
                case EventType.ScrollWheel:
                    if(!rect.Contains(evt.mousePosition)||(GUIUtility.hotControl!=0&&capturedControl!=control))return;
                    NavigationView.Zoom(evt.delta.y);evt.Use();ViewChanged?.Invoke();break;
                case EventType.KeyDown:
                    if(GUIUtility.keyboardControl!=control)return;
                    if(UpdateFlightKey(evt,true)){evt.Use();break;}
                    if(evt.keyCode==KeyCode.F&&!evt.alt&&!evt.control&&!evt.command)
                    {FocusActors();evt.Use();}
                    else if(evt.keyCode==KeyCode.Escape&&capturedControl==control)
                    {CancelNavigation();evt.Use();ViewChanged?.Invoke();}
                    break;
                case EventType.KeyUp:
                    if(GUIUtility.keyboardControl==control&&UpdateFlightKey(evt,false))evt.Use();
                    break;
            }
            if(navigation!=Navigation.None&&GUIUtility.hotControl==control)
                EditorGUIUtility.AddCursorRect(rect,navigation==Navigation.Pan?MouseCursor.Pan:navigation==Navigation.Look?MouseCursor.FPS:MouseCursor.Orbit,control);
        }
        static FlightKeys FlightKey(KeyCode key)
        {
            switch(key)
            {
                case KeyCode.W:return FlightKeys.Forward;
                case KeyCode.S:return FlightKeys.Back;
                case KeyCode.A:return FlightKeys.Left;
                case KeyCode.D:return FlightKeys.Right;
                case KeyCode.Q:return FlightKeys.Down;
                case KeyCode.E:return FlightKeys.Up;
                case KeyCode.LeftShift:case KeyCode.RightShift:return FlightKeys.Fast;
                default:return FlightKeys.None;
            }
        }
        bool UpdateFlightKey(Event evt,bool pressed)
        {
            if(navigation!=Navigation.Look||capturedControl==0||GUIUtility.hotControl!=capturedControl)return false;
            var key=FlightKey(evt.keyCode);
            if(key==FlightKeys.None)return false;
            if(pressed)flightKeys|=key;else flightKeys&=~key;
            if(key!=FlightKeys.Fast)
            {
                if(evt.shift)flightKeys|=FlightKeys.Fast;else flightKeys&=~FlightKeys.Fast;
            }
            return true;
        }
        void UpdateNavigation()
        {
            if(capturedControl==0||renderer==null||!navigationWindow||EditorWindow.focusedWindow!=navigationWindow)
            {CancelNavigation();return;}
            double now=EditorApplication.timeSinceStartup;
            float seconds=(float)Math.Min(.1,Math.Max(0,now-lastNavigationUpdate));lastNavigationUpdate=now;
            if(navigation!=Navigation.Look)return;
            var direction=new Vector3(
                ((flightKeys&FlightKeys.Right)!=0?1:0)-((flightKeys&FlightKeys.Left)!=0?1:0),
                ((flightKeys&FlightKeys.Up)!=0?1:0)-((flightKeys&FlightKeys.Down)!=0?1:0),
                ((flightKeys&FlightKeys.Forward)!=0?1:0)-((flightKeys&FlightKeys.Back)!=0?1:0));
            if(direction==Vector3.zero)return;
            NavigationView.Fly(direction,seconds,(flightKeys&FlightKeys.Fast)!=0);
            navigationWindow.Repaint();ViewChanged?.Invoke();
        }
        public void CancelNavigation() => FinishNavigation(false);
        void FinishNavigation(bool applyShotDrag)
        {
            if(navigation==Navigation.Look)EditorGUIUtility.SetWantsMouseJumping(0);
            if(capturedControl!=0&&GUIUtility.hotControl==capturedControl)GUIUtility.hotControl=0;
            capturedControl=0;navigation=Navigation.None;flightKeys=FlightKeys.None;navigationWindow=null;
            EditorApplication.update-=UpdateNavigation;
            var apply=applyCameraShotDrag;
            if(apply==null)return;
            applyCameraShotDrag=null;
            bool valid=TryGetCameraShotPlacement(out var offset,out var lookAt,out _);
            shotPlacementView=null;
            if(applyShotDrag&&valid)apply(offset,lookAt);
        }
        public void CancelInteraction()
        {
            CancelNavigation();CancelEffectHandle();CancelHitSizeHandle();
        }
        public void FocusActors()
        {
            if(renderer==null)return;
            var bounds=PlacingCameraShot&&CameraShotActor?BoundsFor(CameraShotActor):ActorBounds();
            NavigationView.Frame(bounds,viewportAspect,NavigationFov);ViewChanged?.Invoke();
        }
        public void ResetView()
        {
            if(renderer==null)return;
            view.Reset(ActorBounds().center);ViewChanged?.Invoke();
        }
        Bounds ActorBounds()
        {
            var bounds=BoundsFor(player);if(target&&target.activeSelf)bounds.Encapsulate(BoundsFor(target));return bounds;
        }
        static Bounds BoundsFor(GameObject actor)
        {
            bool found=false;var bounds=new Bounds(actor.transform.position+Vector3.up*.9f,new Vector3(.7f,1.8f,.7f));
            foreach(var item in actor.GetComponentsInChildren<Renderer>())
            {
                if(!item.enabled||!item.gameObject.activeInHierarchy)continue;
                var candidate=item.bounds;
                if(!Finite(candidate.center)||!Finite(candidate.extents))continue;
                if(found)bounds.Encapsulate(candidate);else {bounds=candidate;found=true;}
            }
            return bounds;
        }
        static bool Finite(Vector3 value) => !float.IsNaN(value.x)&&!float.IsInfinity(value.x)&&!float.IsNaN(value.y)&&!float.IsInfinity(value.y)&&!float.IsNaN(value.z)&&!float.IsInfinity(value.z);
        internal bool BeginCameraShotPlacement(CombatCameraShot shot)
        {
            var actor=CameraShotActor;
            if(renderer==null||!actor||World!=null||transition!=null||shot==null||
                !shot.TryGetPose(actor.transform,Cursor,out var position,out var rotation,out var fov,GameplayPreview)||
                !shot.TrySample(Cursor,out var offset,out var lookAt,out _,GameplayPreview))return false;
            CancelInteraction();
            PlacementUsesGameplayCamera=false;
            shotPlacementView=new CombatPreviewCamera();
            shotPlacementView.SetFraming(position,rotation,Vector3.Distance(offset,lookAt));
            ShotPlacementFov=fov;
            return true;
        }

        internal bool TryGetCameraShotPlacement(out Vector3 offset,out Vector3 lookAt,out float fov)
        {
            offset=default;lookAt=default;fov=ShotPlacementFov;
            var actor=CameraShotActor;
            if(!PlacingCameraShot||!actor)return false;
            var anchor=actor.transform;
            var worldToActor=Quaternion.Inverse(CombatCameraShot.AnchorFacing(anchor));
            offset=worldToActor*(shotPlacementView.Position-anchor.position);
            lookAt=worldToActor*(shotPlacementView.Pivot-anchor.position);
            return Finite(offset)&&Finite(lookAt)&&(lookAt-offset).sqrMagnitude>=.0001f;
        }

        internal void EndCameraShotPlacement()
        {
            if(!PlacingCameraShot)return;
            CancelNavigation();
            shotPlacementView=null;
        }

        bool TryGetShotFraming(out Pose cameraPose,out float fieldOfView,out float viewDistance)
        {
            cameraPose=default;fieldOfView=0;viewDistance=0;
            if(PlacingCameraShot && PlacementUsesGameplayCamera && CameraShotActor)
            {
                var anchor=CameraShotActor.transform;
                var facing=CombatCameraShot.AnchorFacing(anchor);
                var live=GameplayPreview;
                cameraPose=new Pose(anchor.position+facing*live.Offset,facing*Quaternion.LookRotation(live.LookAt-live.Offset));
                fieldOfView=live.FieldOfView;
                viewDistance=live.Offset.magnitude;
                return true;
            }
            if(ShowCameraShot&&!PlacingCameraShot&&transition==null)
            {
                var instance=(enemyDefinition?World?.target:World?.player)?.runner.Current;
                var action=World==null?pose:instance?.Definition;
                float time=instance?.Time??Cursor;
                var shot=World==null?PreviewedCameraShot:null;
                if(shot==null||!(shot.startTime<=time&&time<=shot.endTime)||action?.cameraShots?.Contains(shot)!=true)
                {
                    shot=CombatCameraShot.FindAt(action,time);
                    if(shot==null&&World==null)
                        shot=action?.cameraShots?.Find(item=>item?.keyframes?.Count>0&&item.endTime==time);
                }
                var actor=CameraShotActor;
                if(actor&&shot!=null&&shot.TryGetPose(actor.transform,time,out var position,out var rotation,out fieldOfView,GameplayPreview))
                {
                    cameraPose=new Pose(position,rotation);
                    viewDistance=Vector3.Distance(position,actor.transform.position);
                    return true;
                }
            }
            return false;
        }
        void PositionCamera(bool framingShot,Pose cameraPose,float fieldOfView,float viewDistance)
        {
            if(!framingShot)
            {
                var cameraView=NavigationView;
                cameraPose=new Pose(cameraView.Position,cameraView.Rotation);
                fieldOfView=NavigationFov;viewDistance=cameraView.Distance;
            }
            var shake=PlacingCameraShot?Vector3.zero:CameraShakeOffset;
            var camera=renderer.camera;
            camera.transform.SetPositionAndRotation(cameraPose.position+cameraPose.rotation*shake,cameraPose.rotation);
            renderer.cameraFieldOfView=fieldOfView;
            camera.nearClipPlane=.05f;camera.farClipPlane=Mathf.Max(50,viewDistance*2+20);
            camera.clearFlags=CameraClearFlags.Color;camera.backgroundColor=CombatStageLighting.Background;
        }
        public Texture2D Capture(int width,int height)
        {
            renderer.BeginStaticPreview(new Rect(0,0,width,height));
            bool framingShot=TryGetShotFraming(out var cameraPose,out var fieldOfView,out var viewDistance);
            PositionCamera(framingShot,cameraPose,fieldOfView,viewDistance);
            PreparePresentationTrails();
            renderer.Render(true);return renderer.EndStaticPreview();
        }
        public void Dispose()
        {
            EndCameraShotPlacement();
            CancelNavigation();
            CancelEffectHandle();ClearPresentation();presentationAudio?.Dispose();presentationAudio=null;
            editedEffect=null;effectEditIdentity=null;effectChanged=null;effectEditMode=CombatEffectEditMode.None;
            ClearEnemyPreview();
            World?.Dispose();World=null;Simulating=false;
            DisposeHitPreview();
            ClearMovementExitPreview();
            pose=null;transition=null;TransitionPlaying=false;
            ResetLocomotion();
            playerAnimation?.Dispose();targetAnimation?.Dispose();playerAnimation=null;targetAnimation=null;
            lightingEnvironment?.Dispose();lightingEnvironment=null;
            renderer?.Cleanup();renderer=null;floor=null;
            if(rangeMesh)UnityEngine.Object.DestroyImmediate(rangeMesh);rangeMesh=null;
            if(sourcePathMesh)UnityEngine.Object.DestroyImmediate(sourcePathMesh);sourcePathMesh=null;
            if(targetPathMesh)UnityEngine.Object.DestroyImmediate(targetPathMesh);targetPathMesh=null;
            foreach(var material in new[]{actorMaterial,targetMaterial,rangeMaterial,floorMaterial,sourcePathMaterial,targetPathMaterial}) if(material)UnityEngine.Object.DestroyImmediate(material);
        }
    }
}
