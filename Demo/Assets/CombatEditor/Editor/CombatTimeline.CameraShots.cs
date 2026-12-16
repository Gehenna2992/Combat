using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatTimeline
    {
        const float CameraKeyframeY = Row - 6;
        const float CameraKeyframeRadius = 4;
        readonly List<Vector2> originalCameraShots = new List<Vector2>();
        readonly Dictionary<string, int> originalCameraShotLanes = new Dictionary<string, int>();
        string cameraKeyframeId;
        List<CombatCameraShot> CameraShots => action?.cameraShots?.FindAll(shot => shot != null) ?? new List<CombatCameraShot>();
        CombatCameraShot FindCameraShot(string id) => action?.cameraShots?.Find(shot => shot != null && shot.id == id);
        public CombatCameraShot SelectedCameraShot => track == CombatTimelineItem.CameraShot ? FindCameraShot(trackId) : null;
        public CombatCameraKeyframe SelectedCameraKeyframe => FindCameraKeyframe(SelectedCameraShot, cameraKeyframeId);
        Vector2 SelectedCameraRange
        {
            get
            {
                var shot = SelectedCameraShot;
                if (shot == null) return Vector2.zero;
                return SelectedCameraKeyframe is CombatCameraKeyframe key
                    ? Vector2.one * CameraKeyframeTime(shot, key)
                    : new Vector2(shot.startTime, shot.endTime);
            }
        }

        static CombatCameraKeyframe FindCameraKeyframe(CombatCameraShot shot, string id)
            => string.IsNullOrEmpty(id) ? null : shot?.keyframes?.Find(key => key != null && key.id == id);

        static float CameraKeyframeTime(CombatCameraShot shot, CombatCameraKeyframe key)
            => Mathf.Lerp(shot.startTime, shot.endTime, key.normalizedTime);

        int FirstCameraShotRow => FirstEffectRow + EffectRowCount;
        int CameraShotRowCount => (action?.cameraShots?.Count ?? 0) == 0 ? 0 : LaneCount(CameraShotLanes(CameraShots));
        int[] CameraShotLanes(List<CombatCameraShot> shots) => PackLanes(shots, shot => shot.id, shot => shot.startTime, shot => shot.endTime,
            CombatTimelineItem.CameraShot, originalCameraShotLanes);

        static int LaneCount(int[] lanes)
        {
            int count = 0;
            foreach (int lane in lanes) count = Mathf.Max(count, lane + 1);
            return count;
        }

        int CameraShotRow(string id)
        {
            var shots = CameraShots;
            int index = shots.FindIndex(shot => shot.id == id);
            return index < 0 ? -1 : FirstCameraShotRow + CameraShotLanes(shots)[index];
        }

        internal static string CameraShotName(CombatCameraShot shot) => CueName(shot?.displayName, "演出镜头");

        static string CameraShotDescription(CombatCameraShot shot) => CameraShotName(shot) +
            "\n拖动两端调整区间，右键添加镜头关键帧。";

        void LabelCameraShots()
        {
            var shots = CameraShots;
            if (shots.Count == 0) return;
            var lanes = CameraShotLanes(shots);
            int firstRow = FirstCameraShotRow, count = LaneCount(lanes);
            for (int i = 0; i < count; i++)
            {
                string label = i == 0 ? "演出镜头" : "演出镜头 " + (i + 1);
                AddRowLabel(label, firstRow + i, label);
            }
            for (int i = 0; i < shots.Count; i++)
            {
                var shot = shots[i];
                AddBarLabel(CameraShotName(shot), shot.startTime, shot.endTime, firstRow + lanes[i],
                    CameraShotDescription(shot), "演出镜头-" + shot.id, top: 2);
            }
        }

        void DrawCameraShots(Painter2D painter)
        {
            var shots = CameraShots;
            if (shots.Count == 0) return;
            var lanes = CameraShotLanes(shots);
            int firstRow = FirstCameraShotRow;
            var color = new Color(.63f, .45f, .22f);
            for (int i = 0; i < shots.Count; i++)
            {
                var shot = shots[i];
                int row = firstRow + lanes[i];
                Bar(painter, shot.startTime, shot.endTime, row, color,
                    IsWorkspaceSelected(CombatTimelineItem.CameraShot, shot.id));
                DrawCameraKeyframes(painter, shot, row);
            }
        }

        float CameraKeyframeX(CombatCameraShot shot, float time)
        {
            float start = X(shot.startTime), end = X(shot.endTime);
            float inset = Mathf.Clamp((end - start) * .25f, 0, CameraKeyframeRadius + 1);
            // Offset endpoint diamonds inward so adjacent shots can show both keys.
            return Mathf.Clamp(Mathf.Clamp(X(time), start + inset, end - inset), Left, Left + Width);
        }

        void DrawCameraKeyframes(Painter2D painter, CombatCameraShot shot, int row)
        {
            if (shot.keyframes == null || VisibleRow(row) < 0) return;
            float y = RowY(row) + CameraKeyframeY;
            foreach (var key in shot.keyframes)
            {
                if (key == null) continue;
                float time = CameraKeyframeTime(shot, key);
                if (!CombatValidation.Finite(time) || time < viewStart || time > viewStart + VisibleDuration) continue;
                float x = CameraKeyframeX(shot, time), r = CameraKeyframeRadius;
                bool selected = track == CombatTimelineItem.CameraShot && shot.id == trackId && key.id == cameraKeyframeId;
                painter.fillColor = selected ? Color.white : new Color(1f, .81f, .41f);
                painter.strokeColor = new Color(.2f, .13f, .06f);
                painter.lineWidth = 1;
                painter.BeginPath();
                painter.MoveTo(new Vector2(x, y - r));
                painter.LineTo(new Vector2(x + r, y));
                painter.LineTo(new Vector2(x, y + r));
                painter.LineTo(new Vector2(x - r, y));
                painter.ClosePath(); painter.Fill(); painter.Stroke();
            }
        }

        CombatCameraShot CameraShotAt(Vector2 point, out CombatCameraKeyframe keyframe, bool pickKeyframe = true)
        {
            keyframe = null;
            var shots = CameraShots;
            if (shots.Count == 0) return null;
            var lanes = CameraShotLanes(shots);
            CombatCameraShot hitShot = null, hitKeyOwner = null;
            float closest = CameraKeyframeRadius + 2;
            for (int i = shots.Count - 1; i >= 0; i--)
            {
                var shot = shots[i];
                int row = FirstCameraShotRow + lanes[i];
                if (!Hit(point, shot.startTime, shot.endTime, row)) continue;
                hitShot ??= shot;
                if (!pickKeyframe || shot.keyframes == null || Mathf.Abs(point.y - RowY(row) - CameraKeyframeY) > CameraKeyframeRadius + 2) continue;
                foreach (var key in shot.keyframes)
                {
                    if (key == null || string.IsNullOrEmpty(key.id)) continue;
                    float time = CameraKeyframeTime(shot, key);
                    if (!CombatValidation.Finite(time) || time < viewStart || time > viewStart + VisibleDuration) continue;
                    float distance = Mathf.Abs(point.x - CameraKeyframeX(shot, time));
                    if (distance >= closest) continue;
                    closest = distance;
                    keyframe = key;
                    hitKeyOwner = shot;
                }
            }
            return hitKeyOwner ?? hitShot;
        }

        void SelectCameraShotAt(Vector2 point, bool pickKeyframe)
        {
            var shot = CameraShotAt(point, out var key, pickKeyframe);
            if (shot == null) return;
            track = CombatTimelineItem.CameraShot;
            trackId = shot.id;
            cameraKeyframeId = key?.id;
            if (key != null) { originalStart = originalEnd = CameraKeyframeTime(shot, key); return; }
            originalStart = shot.startTime;
            originalEnd = shot.endTime;
        }

        public bool SelectCameraKeyframe(string id)
        {
            foreach (var shot in CameraShots)
            {
                var key = FindCameraKeyframe(shot, id);
                if (key == null) continue;
                SelectCameraKeyframe(shot, key);
                return true;
            }
            return false;
        }

        void SelectCameraKeyframe(CombatCameraShot shot, CombatCameraKeyframe key)
        {
            EndDrag();
            track = CombatTimelineItem.CameraShot;
            trackId = shot.id;
            cameraKeyframeId = key.id;
            RevealSelection(); canvas.MarkDirtyRepaint(); SelectionChanged?.Invoke();
            ScrubCameraKeyframe();
        }

        void ScrubCameraKeyframe()
        {
            if (SelectedCameraKeyframe is CombatCameraKeyframe key)
            {
                SetCursor(CameraKeyframeTime(SelectedCameraShot, key));
                Scrubbed?.Invoke(cursor);
            }
        }

        void SnapCameraKeyframeTime(CombatCameraShot shot, float requestedTime, out float time, out float normalizedTime)
        {
            time = requestedTime <= shot.startTime ? shot.startTime : requestedTime >= shot.endTime ? shot.endTime :
                Mathf.Clamp(Snap(requestedTime), shot.startTime, shot.endTime);
            normalizedTime = Mathf.InverseLerp(shot.startTime, shot.endTime, time);
        }

        static CombatCameraKeyframe CameraKeyframeAtTime(CombatCameraShot shot, float normalizedTime, CombatCameraKeyframe except = null)
            => shot.keyframes?.Find(key => key != null && key != except &&
                Mathf.Abs(key.normalizedTime - normalizedTime) <= CombatCameraShot.KeyTimeTolerance);

        public bool AddCameraKeyframeAtCursor()
        {
            var shot = SelectedCameraShot;
            if (shot == null) return false;
            float time = cursor >= shot.startTime && cursor <= shot.endTime ? cursor : Mathf.Lerp(shot.startTime, shot.endTime, .5f);
            return AddCameraKeyframe(shot, time);
        }

        bool AddCameraKeyframe(CombatCameraShot shot, float time)
        {
            if (!set || shot == null || !(shot.endTime > shot.startTime) || !CombatValidation.Finite(time)) return false;
            SnapCameraKeyframeTime(shot, time, out time, out float normalizedTime);
            var existing = CameraKeyframeAtTime(shot, normalizedTime);
            if (existing != null) { SelectCameraKeyframe(shot, existing); return true; }

            var key = new CombatCameraKeyframe { normalizedTime = normalizedTime, useGameplayCamera = normalizedTime == 0 && shot.useGameplayCamera };
            float nextTime = float.PositiveInfinity;
            if (shot.keyframes != null)
                foreach (var next in shot.keyframes)
                {
                    if (next == null || !(next.normalizedTime > normalizedTime && next.normalizedTime < nextTime)) continue;
                    nextTime = next.normalizedTime;
                    key.interpolation = next.interpolation;
                }
            if (shot.TrySample(time, out var position, out var lookAt, out float fieldOfView, CombatCameraShot.GameplayView.Preview(set.cameraProfile)))
            {
                key.offset = position;
                key.lookAtOffset = lookAt;
                key.fieldOfView = fieldOfView;
            }
            else
            {
                key.offset = shot.offset;
                key.lookAtOffset = shot.lookAtOffset;
                key.fieldOfView = shot.fieldOfView;
            }
            Mutate("添加镜头关键帧", () =>
            {
                (shot.keyframes ??= new List<CombatCameraKeyframe>()).Add(key);
                track = CombatTimelineItem.CameraShot;
                trackId = shot.id;
                cameraKeyframeId = key.id;
            });
            ScrubCameraKeyframe();
            return true;
        }

        public bool DeleteSelectedCameraKeyframe()
        {
            var shot = SelectedCameraShot;
            var key = SelectedCameraKeyframe;
            if (!set || key == null) return false;
            Mutate("删除镜头关键帧", () => { shot.keyframes.Remove(key); cameraKeyframeId = null; });
            return true;
        }

        bool TryRetimeCameraKeyframe(float time, out float normalizedTime)
        {
            normalizedTime = 0;
            var shot = SelectedCameraShot;
            var key = SelectedCameraKeyframe;
            if (key == null || !(shot.endTime > shot.startTime) || !CombatValidation.Finite(time)) return false;
            SnapCameraKeyframeTime(shot, time, out _, out normalizedTime);
            return !normalizedTime.Equals(key.normalizedTime) && CameraKeyframeAtTime(shot, normalizedTime, key) == null;
        }

        bool EditCameraKeyframeTime(float time)
        {
            if (!TryRetimeCameraKeyframe(time, out float normalizedTime)) { SelectionChanged?.Invoke(); return false; }
            var key = SelectedCameraKeyframe;
            Mutate("调整镜头关键帧时间", () => key.normalizedTime = normalizedTime);
            ScrubCameraKeyframe();
            return true;
        }

        void AddCameraKeyframeMenu(DropdownMenu menu, Vector2 point, Func<bool> currentAction, string shotId)
        {
            float time = Time(point.x);
            menu.AppendAction("在此添加镜头关键帧", _ =>
            {
                if (currentAction()) AddCameraKeyframe(FindCameraShot(shotId), time);
            });
        }

        void AddSelectedCameraKeyframeMenu(DropdownMenu menu, Func<bool> currentAction, string shotId, string keyId)
        {
            menu.AppendAction("编辑所选关键帧", _ =>
            {
                var shot = currentAction() ? FindCameraShot(shotId) : null;
                var key = FindCameraKeyframe(shot, keyId);
                if (key != null) SelectCameraKeyframe(shot, key);
            });
            menu.AppendAction("删除所选关键帧", _ =>
            {
                var shot = currentAction() ? FindCameraShot(shotId) : null;
                if (FindCameraKeyframe(shot, keyId) == null) return;
                track = CombatTimelineItem.CameraShot; trackId = shotId; cameraKeyframeId = keyId;
                DeleteSelectedCameraKeyframe();
            });
        }

        void SnapshotCameraShots()
        {
            originalCameraShots.Clear();
            originalCameraShotLanes.Clear();
            if ((action.cameraShots?.Count ?? 0) == 0) return;
            foreach (var shot in action.cameraShots)
                originalCameraShots.Add(shot == null ? Vector2.zero : new Vector2(shot.startTime, shot.endTime));
            var shots = CameraShots;
            var lanes = CameraShotLanes(shots);
            for (int i = 0; i < shots.Count; i++)
                if (shots[i].id != null) originalCameraShotLanes[shots[i].id] = lanes[i];
        }

        void ClampCameraShots()
        {
            for (int i = 0; i < (action.cameraShots?.Count ?? 0) && i < originalCameraShots.Count; i++)
            {
                var shot = action.cameraShots[i];
                if (shot == null) continue;
                var range = ClampRange(originalCameraShots[i]);
                shot.startTime = range.x;
                shot.endTime = range.y;
            }
        }

        void AddCameraShot(float time)
        {
            float start = Mathf.Clamp(Snap(time), 0, Mathf.Max(0, action.duration - RangeFrame));
            float limit = action.duration;
            if (TryFindCameraShotGap(start, RangeFrame, out var gap))
            {
                start = gap.x;
                limit = gap.y;
            }
            var shot = new CombatCameraShot { startTime = start };
            shot.endTime = Mathf.Min(limit, start + Mathf.Max(RangeFrame, Snap(shot.endTime)));
            shot.blendIn = Mathf.Min(shot.blendIn, (shot.endTime - start) * .5f);
            Mutate("添加演出镜头", () =>
            {
                action.cameraShots ??= new List<CombatCameraShot>();
                action.cameraShots.Add(shot);
                track = CombatTimelineItem.CameraShot;
                trackId = shot.id;
                cameraKeyframeId = null;
            });
        }

        internal static void AssignNewCameraShotIds(CombatCameraShot shot, string id)
        {
            shot.id = id;
            if (shot.keyframes != null)
                foreach (var key in shot.keyframes)
                    if (key != null) key.id = Guid.NewGuid().ToString("N");
        }

        void DuplicateCameraShot(CombatCameraShot source)
        {
            var copy = source.Copy();
            AssignNewCameraShotIds(copy, Guid.NewGuid().ToString("N"));
            copy.displayName = CameraShotName(copy) + " 副本";
            float length = source.endTime - source.startTime;
            if (length > 0 && TryFindCameraShotGap(source.endTime, length, out var gap))
            {
                copy.startTime = gap.x;
                copy.endTime = Mathf.Min(gap.x + length, gap.y);
            }
            Mutate("复制演出镜头", () => { action.cameraShots.Add(copy); trackId = copy.id; });
        }

        bool TryFindCameraShotGap(float preferredStart, float minimumDuration, out Vector2 result)
        {
            var shots = CameraShots;
            shots.RemoveAll(shot => !CombatValidation.Finite(shot.startTime) || !CombatValidation.Finite(shot.endTime)
                || shot.endTime <= shot.startTime);
            shots.Sort((a, b) => a.startTime.CompareTo(b.startTime));
            float previousEnd = 0;
            Vector2? earlierGap = null;
            for (int i = 0; i <= shots.Count; i++)
            {
                float nextStart = i < shots.Count ? Mathf.Clamp(shots[i].startTime, 0, action.duration) : action.duration;
                float start = Mathf.Max(preferredStart, previousEnd);
                if (Fits(start, nextStart))
                {
                    result = new Vector2(start, nextStart);
                    return true;
                }
                if (earlierGap == null && Fits(previousEnd, nextStart))
                    earlierGap = new Vector2(previousEnd, nextStart);
                if (i < shots.Count) previousEnd = Mathf.Max(previousEnd, shots[i].endTime);
            }
            result = earlierGap.GetValueOrDefault();
            return earlierGap.HasValue;

            bool Fits(float start, float end) => start < end && start + minimumDuration <= end;
        }
    }
}
