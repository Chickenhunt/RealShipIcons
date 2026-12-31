using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealShipIcons
{
    [KSPAddon(KSPAddon.Startup.SpaceCentre, false)]
    public class SnapshotBackfillSpaceCentre : SnapshotBackfill { }

    [KSPAddon(KSPAddon.Startup.TrackingStation, false)]
    public class SnapshotBackfillTrackingStation : SnapshotBackfill { }

    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class SnapshotBackfillFlight : SnapshotBackfill
    {
        protected override bool InFlight { get { return true; } }
    }

    /// <summary>
    /// Gives vessels that have no current icon (never flown since installing the mod, or only an older
    /// flat icon) a snapshot built from the save data: the parts' models are assembled off-screen from the
    /// saved part positions and photographed, one vessel per tick, so the cost is spread thin.
    /// Vessels that later get loaded in flight are re-photographed from the real thing by VesselCapturer.
    /// </summary>
    public abstract class SnapshotBackfill : MonoBehaviour
    {
        private static readonly HashSet<Guid> Attempted = new HashSet<Guid>();
        private static string attemptedSave;

        private float nextTick;
        private bool warned;

        /// <summary>Lets every vessel without a current icon be tried again (after the settings changed).</summary>
        public static void ResetAttempted()
        {
            Attempted.Clear();
        }

        protected virtual bool InFlight { get { return false; } }

        private void Start()
        {
            Settings.EnsureLoaded();
            nextTick = Time.realtimeSinceStartup + 2f;
            if (attemptedSave != HighLogic.SaveFolder)
            {
                Attempted.Clear();
                attemptedSave = HighLogic.SaveFolder;
            }
        }

        private void Update()
        {
            if (!Settings.Backfill || !Settings.Enabled) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextTick) return;
            nextTick = now + (InFlight ? 0.6f : 0.2f);

            if (InFlight && (!FlightGlobals.ready || Time.deltaTime > 0.05f)) return;
            if (HighLogic.CurrentGame == null || HighLogic.CurrentGame.flightState == null) return;

            List<ProtoVessel> list = HighLogic.CurrentGame.flightState.protoVessels;
            if (list == null) return;

            for (int i = 0; i < list.Count; i++)
            {
                ProtoVessel pv = list[i];
                if (pv == null || pv.vesselID == Guid.Empty) continue;
                if (Attempted.Contains(pv.vesselID)) continue;
                if (!Settings.ShouldCapture(pv.vesselType)) continue;
                if (pv.vesselRef != null && pv.vesselRef.loaded) continue;
                if (IconCache.HasCurrent(pv.vesselID)) continue;

                Attempted.Add(pv.vesselID);
                try
                {
                    SnapshotResult shot = SnapshotRenderer.RenderProto(pv);
                    if (shot != null)
                        IconCache.Store(pv.vesselID, shot);
                }
                catch (Exception ex)
                {
                    if (!warned)
                    {
                        warned = true;
                        Log.Error("Backfill failed (further failures are not logged): " + ex);
                    }
                }
                return;   // one vessel per tick
            }

            IconCache.FlushDirty(false);
        }

        private void OnDestroy()
        {
            IconCache.FlushDirty(true);
        }
    }
}
