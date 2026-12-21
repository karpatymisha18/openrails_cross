// COPYRIGHT 2012, 2013 by the Open Rails project.
// 
// This file is part of Open Rails.
// 
// Open Rails is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Open Rails is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Open Rails.  If not, see <http://www.gnu.org/licenses/>.

// This file is the responsibility of the 3D & Environment Team. 

using Orts.Formats.Msts;
using Orts.Parsers.Msts;
using Orts.Simulation.AIs;
using Orts.Simulation.Physics;
using ORTS.Common;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Orts.Simulation
{
    public class LevelCrossings
    {
        const float MaximumActivationDistance = 2000;
        
        readonly Simulator Simulator;
        public readonly Dictionary<int, LevelCrossingItem> TrackCrossingItems;
        public readonly Dictionary<int, LevelCrossingItem> RoadCrossingItems;
        public readonly Dictionary<LevelCrossingItem, LevelCrossingItem> RoadToTrackCrossingItems = new Dictionary<LevelCrossingItem, LevelCrossingItem>();
        // Keep physical WORLD crossings independently of the one-to-one TDB item lookup.
        // Multiple WORLD objects can legitimately reference the same rail TrItem.
        readonly List<LevelCrossing> crossingGroups = new List<LevelCrossing>();

        public object Program { get; private set; }

        // Snapshot for dispatcher panels and diagnostics. Each physical crossing is represented once.
        public IList<LevelCrossing> GetCrossings()
        {
            return crossingGroups.OrderBy(group => group.Id).ToList();
        }

        /// <summary>
        /// Finds the closest registered physical crossing to a scenery object.
        /// Used by the separate R-rrcros_lighters static animation in route WORLD files.
        /// </summary>
        public LevelCrossing GetNearestCrossing(WorldPosition position, float maximumDistance)
        {
            LevelCrossing nearest = null;
            var bestDistanceSquared = (double)maximumDistance * maximumDistance;
            foreach (var crossing in GetCrossings())
            {
                var dx = (crossing.Position.TileX - position.TileX) * 2048.0 + crossing.Position.Location.X - position.Location.X;
                var dz = (crossing.Position.TileZ - position.TileZ) * 2048.0 + crossing.Position.Location.Z - position.Location.Z;
                var distanceSquared = dx * dx + dz * dz;
                if (distanceSquared < bestDistanceSquared)
                {
                    bestDistanceSquared = distanceSquared;
                    nearest = crossing;
                }
            }
            return nearest;
        }

        public LevelCrossings(Simulator simulator)
        {
            Simulator = simulator;
            TrackCrossingItems = simulator.TDB != null && simulator.TDB.TrackDB != null && simulator.TDB.TrackDB.TrackNodes != null && simulator.TDB.TrackDB.TrItemTable != null 
                ? GetLevelCrossingsFromDB(simulator.TDB.TrackDB.TrackNodes, simulator.TDB.TrackDB.TrItemTable) : new Dictionary<int, LevelCrossingItem>();
            RoadCrossingItems = simulator.RDB != null && simulator.RDB.RoadTrackDB != null && simulator.RDB.RoadTrackDB.TrackNodes != null && simulator.RDB.RoadTrackDB.TrItemTable != null
                ? GetLevelCrossingsFromDB(simulator.RDB.RoadTrackDB.TrackNodes, simulator.RDB.RoadTrackDB.TrItemTable) : new Dictionary<int, LevelCrossingItem>();

            // Build the complete route crossing registry from WORLD files at startup.
            // The 3D viewer streams scenery lazily, so relying on LevelCrossingShape
            // construction makes the dispatcher list depend on the player's location.
            LoadRouteCrossingsFromWorldFiles();
        }

        void LoadRouteCrossingsFromWorldFiles()
        {
            var worldPath = Path.Combine(Simulator.RoutePath, "WORLD");
            if (!Directory.Exists(worldPath))
            {
                Trace.TraceWarning("Level crossing scan skipped: WORLD directory not found at {0}.", worldPath);
                return;
            }

            string[] worldFiles;
            try
            {
                worldFiles = Directory.GetFiles(worldPath, "*.w", SearchOption.AllDirectories);
            }
            catch (Exception error)
            {
                Trace.TraceWarning("Unable to enumerate route WORLD files for level crossings: {0}", error);
                return;
            }

            var loadedObjects = 0;
            var registeredCrossings = 0;
            foreach (var worldFileName in worldFiles)
            {
                // Only coordinate-tile WORLD files contain level-crossing scenery.
                // Routes may also contain helper files such as QDirection.w; these
                // are not named with the MSTS tile coordinate convention.
                var worldFileLeafName = Path.GetFileName(worldFileName);
                if (!System.Text.RegularExpressions.Regex.IsMatch(
                    worldFileLeafName, @"^w[+-]\d{6}[+-]\d{6}\.w$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    Trace.TraceInformation("Skipping non-tile WORLD file during level crossing scan: {0}.", worldFileName);
                    continue;
                }

                try
                {
                    var worldFile = new WorldFile(worldFileName, new List<TokenID> { TokenID.LevelCr });
                    foreach (var crossingObject in worldFile.Tr_Worldfile.OfType<LevelCrossingObj>())
                    {
                        loadedObjects++;
                        if (crossingObject.Position == null)
                        {
                            Trace.TraceWarning("Level crossing WORLD object UID {0} in {1} has no Position.", crossingObject.UID, worldFileName);
                            continue;
                        }

                        var trackIds = crossingObject.trItemIDList.Where(id => id.db == 0).Select(id => id.dbID).Distinct().ToArray();
                        var roadIds = crossingObject.trItemIDList.Where(id => id.db == 1).Select(id => id.dbID).Distinct().ToArray();

                        // Keep the exact WORLD-to-database references in the route log.
                        // This makes it possible to diagnose missing/invalid links without
                        // relying on whether the corresponding scenery tile is visible.
                        Trace.TraceInformation(
                            "Level crossing WORLD link: file={0}, UID={1}, rail TrItemID=[{2}], road TrItemID=[{3}], all refs=[{4}].",
                            worldFileName, crossingObject.UID,
                            String.Join(", ", trackIds), String.Join(", ", roadIds),
                            String.Join(", ", crossingObject.trItemIDList.Select(id => id.db + ":" + id.dbID)));

                        if (trackIds.Length == 0 || roadIds.Length == 0)
                        {
                            Trace.TraceWarning("Level crossing WORLD object UID {0} in {1} has no rail or road TrItemID.", crossingObject.UID, worldFileName);
                            continue;
                        }

                        var location = new WorldLocation(worldFile.TileX, worldFile.TileZ,
                            crossingObject.Position.X, crossingObject.Position.Y, crossingObject.Position.Z);
                        var position = new WorldPosition(location);
                        if (CreateLevelCrossing(position, trackIds, roadIds,
                            crossingObject.levelCrParameters?.warningTime ?? 10f,
                            crossingObject.levelCrParameters?.minimumDistance ?? 50f) != null)
                            registeredCrossings++;
                    }
                }
                catch (Exception error)
                {
                    Trace.TraceWarning("Unable to scan level crossings in WORLD file {0}: {1}", worldFileName, error);
                }
            }

            Trace.TraceInformation("Route level crossing scan: {0} WORLD objects, {1} registered physical crossings, {2} WORLD files.",
                loadedObjects, registeredCrossings, worldFiles.Length);
        }

        static Dictionary<int, LevelCrossingItem> GetLevelCrossingsFromDB(TrackNode[] trackNodes, TrItem[] trItemTable)
        {
            return (from trackNode in trackNodes
                    where trackNode != null && trackNode.TrVectorNode != null && trackNode.TrVectorNode.NoItemRefs > 0
                    from itemRef in trackNode.TrVectorNode.TrItemRefs.Distinct()
                    where trItemTable[itemRef] != null && trItemTable[itemRef].ItemType == TrItem.trItemType.trXING
                    select new KeyValuePair<int, LevelCrossingItem>(itemRef, new LevelCrossingItem(trackNode, trItemTable[itemRef])))
                    .ToDictionary(_ => _.Key, _ => _.Value);
        }

        /// <summary>
        /// Creates a level crossing from its track and road component IDs.
        /// </summary>
        /// <param name="position">Position of the level crossing object for error reporting.</param>
        /// <param name="trackIDs">List of TrItem IDs (from the track database) for the track crossing items.</param>
        /// <param name="roadIDs">List of TrItem IDs (from the road database) for the road crossing items.</param>
        /// <param name="warningTime">Time that gates should be closed prior to a train arriving (seconds).</param>
        /// <param name="minimumDistance">Minimum distance from the gates that a train is allowed to stop and have the gates open (meters).</param>
        /// <returns>The level crossing object comprising of the specified track and road items plus warning and distance configuration.</returns>
        public LevelCrossing CreateLevelCrossing(WorldPosition position, IEnumerable<int> trackIDs, IEnumerable<int> roadIDs, float warningTime, float minimumDistance)
        {
            var trackIdArray = trackIDs.Distinct().ToArray();
            var roadIdArray = roadIDs.Distinct().ToArray();

            // The route-wide WORLD scan may have registered this object before its
            // scenery tile is streamed. Reuse that group even if the WORLD TrItem
            // references appear in a different order in the streamed scenery object.
            var matchingReferences = crossingGroups.Where(crossing =>
                crossing.TrackItemIds.OrderBy(id => id).SequenceEqual(trackIdArray.OrderBy(id => id)) &&
                crossing.RoadItemIds.OrderBy(id => id).SequenceEqual(roadIdArray.OrderBy(id => id))).ToArray();

            // Prefer an exact WORLD position match. The streamed scenery object's
            // position can differ slightly from the position reconstructed by the
            // route-wide WORLD scan, so fall back to the nearest group with the same
            // rail/road references. This keeps the dispatcher and animated shape on
            // the same state object without merging groups that have different refs.
            var existing = matchingReferences
                .Where(crossing =>
                    crossing.Position.TileX == position.TileX &&
                    crossing.Position.TileZ == position.TileZ &&
                    Math.Abs(crossing.Position.Location.X - position.Location.X) < 0.1f &&
                    Math.Abs(crossing.Position.Location.Y - position.Location.Y) < 0.1f &&
                    Math.Abs(crossing.Position.Location.Z - position.Location.Z) < 0.1f)
                .FirstOrDefault();

            if (existing == null && matchingReferences.Length > 0)
            {
                existing = matchingReferences
                    .OrderBy(crossing =>
                    {
                        var dx = (crossing.Position.TileX - position.TileX) * 2048.0 + crossing.Position.Location.X - position.Location.X;
                        var dy = crossing.Position.Location.Y - position.Location.Y;
                        var dz = (crossing.Position.TileZ - position.TileZ) * 2048.0 + crossing.Position.Location.Z - position.Location.Z;
                        return dx * dx + dy * dy + dz * dz;
                    })
                    .FirstOrDefault();
            }

            if (existing != null)
                return existing;

            // A scenery object can reference stale or missing TDB/RDB item IDs.
            // Do not let one bad reference abort loading of the entire crossing list.
            var missingTrackIds = trackIdArray.Where(id => !TrackCrossingItems.ContainsKey(id)).ToArray();
            var missingRoadIds = roadIdArray.Where(id => !RoadCrossingItems.ContainsKey(id)).ToArray();
            if (missingTrackIds.Length > 0 || missingRoadIds.Length > 0)
            {
                Trace.TraceWarning(
                    "{0} level crossing was not registered: missing rail TrItemID(s) [{1}], road TrItemID(s) [{2}].",
                    position, String.Join(", ", missingTrackIds), String.Join(", ", missingRoadIds));
                return null;
            }

            var trackItems = trackIdArray.Select(id => TrackCrossingItems[id]).ToArray();
            var roadItems = roadIdArray.Select(id => RoadCrossingItems[id]).ToArray();
            if (trackItems.Length != roadItems.Length)
                Trace.TraceWarning("{0} level crossing contains {1} rail and {2} road items; expected them to match.", position, trackItems.Length, roadItems.Length);
            var pairedItems = Math.Min(trackItems.Length, roadItems.Length);
            for (var i = 0; i < pairedItems; i++)
                if (!RoadToTrackCrossingItems.ContainsKey(roadItems[i]))
                    RoadToTrackCrossingItems.Add(roadItems[i], trackItems[i]);
            var group = new LevelCrossing(position, trackItems.Union(roadItems), trackIdArray, roadIdArray, warningTime, minimumDistance);
            crossingGroups.Add(group);
            return group;
        }

        [CallOnThread("Updater")]
        public void Update(float elapsedClockSeconds)
        {
            foreach (var train in Simulator.Trains)
                UpdateCrossings(train, elapsedClockSeconds);

            // Advance every physical WORLD crossing group. Do not derive this
            // list from TrackCrossingItems: a TrItem can be referenced by more
            // than one physical WORLD object, and its CrossingGroup property is
            // necessarily overwritten as groups are registered. Iterating the
            // dictionary therefore silently skips earlier physical groups (often
            // one side of a paired crossing).
            foreach (var crossing in GetCrossings())
                crossing.UpdateState(elapsedClockSeconds);
        }

        [CallOnThread("Updater")]
        void UpdateCrossings(Train train, float elapsedTime)
        {
            var speedMpS = train.SpeedMpS;
            var absSpeedMpS = Math.Abs(speedMpS);
            var maxSpeedMpS = train.AllowedMaxSpeedMpS;
            var minCrossingActivationSpeed = 5.0f;  //5.0MpS is equalivalent to 11.1mph.  This is the estimated min speed that MSTS uses to activate the gates when in range.
            

            bool validTrain = false;
            bool validStaticConsist = false;
            //var stopTime = elapsedTime; // This has been set up, but it is not being used in the code.
            //stopTime = 0;


            // We only care about crossing items which are:
            //   a) Grouped properly.
            //   b) Within the maximum activation distance of front/rear of the train.
            // Separate tests are performed for present speed and for possible maximum speed to avoid anomolies if train accelerates.
            // Special test is also done to check on section availability to avoid closure beyond signal at danger.

            foreach (var key in TrackCrossingItems.Keys)
            {
                var crossing = TrackCrossingItems[key];
                if (crossing?.CrossingGroup == null)
                    continue;

                var predictedDist = crossing.CrossingGroup.WarningTime * absSpeedMpS;
                var maxPredictedDist = crossing.CrossingGroup.WarningTime * (maxSpeedMpS - absSpeedMpS) / 2; // added distance if train accelerates to maxspeed
                var minimumDist = crossing.CrossingGroup.MinimumDistance;
                var totalDist = predictedDist + minimumDist + 1;
                var totalMaxDist = predictedDist + maxPredictedDist + minimumDist + 1;

                var reqDist = 0f; // actual used distance
                var adjustDist = 0f;


                //  The first 2 tests are critical for STATIC CONSISTS, but at the same time should be mandatory since there should always be checks for any null situation.
                //  The first 2 tests cover a situation where a STATIC consist is found on a crossing attached to a road where other crossings are attached to the same road.
                //  These tests will only allow the activation of the crossing that should be activated but prevent the actvation of the other crossings which was the issue.
                //  The source of the issue is not known yet since this only happens with STATIC consists.

                // The purpose of this test is to validate the static consist that is within vicinity of the crossing.
                if (train.TrainType == Train.TRAINTYPE.STATIC)
                {
                    // An issue was found where a road sharing more than one crossing would have all crossings activated instead of the one crossing when working with STATIC consists.
                    // The test below corrects this, but the source of the issue is not understood.
                    if (!WorldLocation.Within(crossing.Location, train.FrontTDBTraveller.WorldLocation, (minimumDist + (train.Length / 2))) && !WorldLocation.Within(crossing.Location, train.RearTDBTraveller.WorldLocation, (minimumDist + (train.Length / 2))))
                        continue;
                    if (WorldLocation.Within(crossing.Location, train.FrontTDBTraveller.WorldLocation, (minimumDist + (train.Length / 2))) || WorldLocation.Within(crossing.Location, train.RearTDBTraveller.WorldLocation, (minimumDist + (train.Length / 2))))
                    {
                        foreach (var scar in train.Cars)
                        {
                            if (WorldLocation.Within(crossing.Location, scar.WorldPosition.WorldLocation, minimumDist))
                                validStaticConsist = true;
                        }
                    }
                }

                if ((train.TrainType != Train.TRAINTYPE.STATIC) && WorldLocation.Within(crossing.Location, train.FrontTDBTraveller.WorldLocation, totalDist) || WorldLocation.Within(crossing.Location, train.RearTDBTraveller.WorldLocation, totalDist))
                {
                    validTrain = true;
                    reqDist = totalDist;
                }

                else if ((train.TrainType != Train.TRAINTYPE.STATIC) && WorldLocation.Within(crossing.Location, train.FrontTDBTraveller.WorldLocation, totalMaxDist) || WorldLocation.Within(crossing.Location, train.RearTDBTraveller.WorldLocation, totalMaxDist))
                {
                    validTrain = true;
                    reqDist = totalMaxDist;
                }

                if ((train.TrainType == Train.TRAINTYPE.STATIC) && !validStaticConsist && !crossing.StaticConsists.Contains(train))
                {
                    continue;
                }

                if ((train.TrainType != Train.TRAINTYPE.STATIC) && !validTrain && !crossing.Trains.Contains(train))
                {
                    continue;
                }

                // Distances forward from the front and rearwards from the rear.
                var frontDist = crossing.DistanceTo(train.FrontTDBTraveller, reqDist);
                if (frontDist < 0 && train.TrainType != Train.TRAINTYPE.STATIC)
                {
                    frontDist = -crossing.DistanceTo(new Traveller(train.FrontTDBTraveller, Traveller.TravellerDirection.Backward), reqDist + train.Length);
                    if (frontDist > 0)
                    {
                        // Train cannot find crossing.
                        crossing.RemoveTrain(train);
                        continue;
                    }
                }

                var rearDist = -frontDist - train.Length;

                if (train is AITrain aiTrain && (aiTrain.LevelCrossingHornPattern?.ShouldActivate(crossing.CrossingGroup, absSpeedMpS, Math.Min(frontDist, Math.Abs(rearDist))) ?? false))
                {
                    //  Add generic actions if needed
                    aiTrain.AuxActionsContain.CheckGenActions(this.GetType(), crossing.Location, rearDist, frontDist, crossing.TrackIndex, aiTrain.LevelCrossingHornPattern);
                }

                // The tests below is to allow the crossings operate like the crossings under MSTS
                // Tests as follows
                // Train speed is 0.  This was the initial issue that was found under one the MSTS activities.  Activity should start without gates being activated.
                // There are 2 tests for train speed between 0 and 5.0MpS(11.1mph).  Covering forward movement and reverse movement.  
                // The last 2 tests is for testing trains running at line speed, forward or reverse.

                // The crossing only becomes active if the train has been added to the list such as crossing.AddTrain(train).
                // Note: With the conditions below, OR's crossings operates like the crossings in MSTS, with exception to the simulation of the timout below.

                // MSTS did not simulate a timeout, I introduced a simple timout using speedMpS.

                // Depending upon future development in this area, it would probably be best to have the current operation in its own class followed by any new region specific operations. 

                // Recognizing static consists at crossings.
                if ((train.TrainType == Train.TRAINTYPE.STATIC) && validStaticConsist)
                {
                    // This process is to raise the crossing gates if a loose consist rolls through the crossing.
                    if(speedMpS > 0)
                    {
                        frontDist = crossing.DistanceTo(train.FrontTDBTraveller, minimumDist);
                        rearDist = crossing.DistanceTo(train.RearTDBTraveller, minimumDist);
                                                
                        if (frontDist < 0 && rearDist < 0)
                            crossing.RemoveTrain(train);
                    }
                    //adjustDist is used to allow static cars to be placed closer to the crossing without activation.
                    // One example would be industry sidings with a crossing nearby.  This was found in a custom route.
                    if (minimumDist >= 20)
                        adjustDist = minimumDist - 13.5f;
                    else if (minimumDist < 20)
                        adjustDist = minimumDist - 6.5f;
                    frontDist = crossing.DistanceTo(train.FrontTDBTraveller, adjustDist);
                    rearDist = crossing.DistanceTo(train.RearTDBTraveller, adjustDist);
                    // Static consist passed the crossing.
                    if (frontDist < 0 && rearDist < 0)
                        rearDist = crossing.DistanceTo(new Traveller(train.RearTDBTraveller, Traveller.TravellerDirection.Backward), adjustDist);

                   // Testing distance before crossing
                    if (frontDist > 0 && frontDist <= adjustDist)
                        crossing.AddTrain(train);

                    // Testing to check if consist is straddling the crossing.
                    else if (frontDist < 0 && rearDist > 0)
                        crossing.AddTrain(train);

                    // This is an odd test because a custom route has a particular
                    // crossing object placement that is creating different results.
                    // Testing to check if consist is straddling the crossing.
                    else if (frontDist < 0 && rearDist < 0)
                        crossing.AddTrain(train);

                    // Testing distance when past crossing.
                    else if (rearDist <= adjustDist && rearDist > 0)
                        crossing.AddTrain(train);

                    else
                        crossing.RemoveTrain(train);
                }

                // Train is stopped.
                else if ((train is AITrain || train.TrainType == Train.TRAINTYPE.PLAYER || train.TrainType == Train.TRAINTYPE.REMOTE) && Math.Abs(speedMpS) <= Simulator.MaxStoppedMpS && frontDist <= reqDist && (train.ReservedTrackLengthM <= 0 || frontDist < train.ReservedTrackLengthM) && rearDist <= minimumDist)
                {
                    // First test is to simulate a timeout if a train comes to a stop before minimumDist
                    if (frontDist > minimumDist && Simulator.Trains.Contains(train))
                    {
                        crossing.RemoveTrain(train);
                    }
                    // This test is to factor in the train sitting on the crossing at the start of the activity.
                    else
                        crossing.AddTrain(train);
                }

                // Train is travelling toward crossing below 11.1mph.
                else if ((train is AITrain || train.TrainType == Train.TRAINTYPE.PLAYER || train.TrainType == Train.TRAINTYPE.STATIC || train.TrainType == Train.TRAINTYPE.REMOTE) && speedMpS > 0 && speedMpS <= minCrossingActivationSpeed && frontDist <= reqDist && (train.ReservedTrackLengthM <= 0 || frontDist < train.ReservedTrackLengthM) && rearDist <= minimumDist)
                {
                    // This will allow a slow train to approach to the crossing's minmum distance without activating the crossing.
                    if (frontDist <= minimumDist + 65f) // Not all crossing systems operate the same so adding an additional 65 meters is only an option to improve operation.
                        crossing.AddTrain(train);
                }

                // Checking for reverse movement when train is approaching crossing while travelling under 11.1mph.
                else if ((train is AITrain || train.TrainType == Train.TRAINTYPE.PLAYER) && speedMpS < 0 && absSpeedMpS <= minCrossingActivationSpeed && rearDist <= reqDist && (train.ReservedTrackLengthM <= 0 || rearDist < train.ReservedTrackLengthM) && frontDist <= minimumDist)
                {
                    // This will allow a slow train to approach a crossing to a certain point without activating the system.
                    // First test covers front of train clearing crossing.
                    // Second test covers rear of train approaching crossing.
                    if (frontDist > 9.5) // The value of 9.5 which is within minimumDist is used to test against frontDist to give the best possible distance the gates should deactivate.
                        crossing.RemoveTrain(train);
                    else if (rearDist <= minimumDist + 65f) // Not all crossing systems operate the same so adding an additional 65 meters is only an option to improve operation.
                        crossing.AddTrain(train);
                }

                // Checking for reverse movement through crossing when train is travelling above 11.1mph.
                else if ((train is AITrain || train.TrainType == Train.TRAINTYPE.PLAYER || train.TrainType == Train.TRAINTYPE.REMOTE) && speedMpS < 0 && absSpeedMpS > minCrossingActivationSpeed && rearDist <= reqDist && (train.ReservedTrackLengthM <= 0 || rearDist < train.ReservedTrackLengthM) && frontDist <= minimumDist)
                {
                    crossing.AddTrain(train);
                }

                // Player train travelling in forward direction above 11.1mph will activate the crossing.  
                else if ((train is AITrain || train.TrainType == Train.TRAINTYPE.PLAYER || train.TrainType == Train.TRAINTYPE.REMOTE) && speedMpS > 0 && speedMpS > minCrossingActivationSpeed && frontDist <= reqDist && (train.ReservedTrackLengthM <= 0 || frontDist < train.ReservedTrackLengthM) && rearDist <= minimumDist)
                {
                    crossing.AddTrain(train);
                }

                else
                {
                    crossing.RemoveTrain(train);
                }
            }
        }

        public LevelCrossingItem SearchNearLevelCrossing(Train train, float reqDist, bool trainForwards, out float frontDist)
        {
            LevelCrossingItem roadItem = LevelCrossingItem.None;
            frontDist = -1;
            Traveller traveller = trainForwards ? train.FrontTDBTraveller :
                new Traveller(train.RearTDBTraveller, Traveller.TravellerDirection.Backward);
            foreach (var key in TrackCrossingItems.Keys)
            {
                var crossing = TrackCrossingItems[key];
                if (crossing?.CrossingGroup == null)
                    continue;

                if (crossing.Trains.Contains(train))
                {
                    frontDist = crossing.DistanceTo(traveller, reqDist);
                    if (frontDist > 0 && frontDist <= reqDist)
                    {
                        if (RoadToTrackCrossingItems.ContainsValue(crossing))
                        {
                            roadItem = RoadToTrackCrossingItems.FirstOrDefault(x => x.Value == crossing).Key;
                            return roadItem;
                        }
                    }
                }
            }
            return roadItem;
        }
    }

    public class LevelCrossingItem
    {
        readonly TrackNode TrackNode;

        // THREAD SAFETY:
        //   All accesses must be done in local variables. No modifications to the objects are allowed except by
        //   assignment of a new instance (possibly cloned and then modified).
        internal List<Train> Trains = new List<Train>();
        internal List<Train> StaticConsists = new List<Train>();
        public readonly WorldLocation Location;
        public LevelCrossing CrossingGroup { get; internal set; }
        public uint TrackIndex { get { return TrackNode.Index; } }

        public LevelCrossing Crossing { get { return CrossingGroup; } }

        public static LevelCrossingItem None = new LevelCrossingItem();

        public LevelCrossingItem(TrackNode trackNode, TrItem trItem)
        {
            TrackNode = trackNode;
            Location = new WorldLocation(trItem.TileX, trItem.TileZ, trItem.X, trItem.Y, trItem.Z);
        }

        public LevelCrossingItem ()
        {

        }

        [CallOnThread("Updater")]
        public void AddTrain(Train train)
        {
            if(train.TrainType == Train.TRAINTYPE.STATIC)
            {
                var staticConsists = StaticConsists;
                if (!staticConsists.Contains(train))
                {
                    var newStaticConsists = new List<Train>(staticConsists);
                    newStaticConsists.Add(train);
                    StaticConsists = newStaticConsists;
                }

            }
            else
            {
                var trains = Trains;
                if (!trains.Contains(train))
                {
                    var newTrains = new List<Train>(trains);
                    newTrains.Add(train);
                    Trains = newTrains;
                }
            }
        }

        [CallOnThread("Updater")]
        public void RemoveTrain(Train train)
        {
            var trains = Trains;
            var staticConsists = StaticConsists;
            if (staticConsists.Count > 0)
            {
                if (staticConsists.Contains(train))
                {
                    var newStaticConsists = new List<Train>(staticConsists);
                    newStaticConsists.Remove(train);
                    StaticConsists = newStaticConsists;
                }
                // Secondary option to remove Static entry from list in case the above does not work.
                // Since the above process would not be able to remove the static consist from the list when the locomotive attaches to the consist.
                // The process below will be able to do it. 
                else
                {
                    var newStaticConsists = new List<Train>(staticConsists);
                    for (int i = 0; i < newStaticConsists.Count; i++)
                    {
                        if (newStaticConsists[i].TrainType == Train.TRAINTYPE.STATIC)
                        {
                            newStaticConsists.RemoveAt(i);
                        }
                    }
                    StaticConsists = newStaticConsists;
                }
            }
            else if(trains.Count > 0)
            {
                if (trains.Contains(train))
                {
                    var newTrains = new List<Train>(trains);
                    newTrains.Remove(train);
                    Trains = newTrains;
                }
            }
        }

        public float DistanceTo(Traveller traveller)
        {
            return DistanceTo(traveller, float.MaxValue);
        }

        public float DistanceTo(Traveller traveller, float maxDistance)
        {
            return traveller.DistanceTo(TrackNode, Location.TileX, Location.TileZ, Location.Location.X, Location.Location.Y, Location.Location.Z, maxDistance);
        }
    }

    public enum LevelCrossingControlMode
    {
        Automatic,
        ManualOpen,
        ManualClosed
    }

    public class LevelCrossing
    {
        const float DispatcherWarningDurationSeconds = 10f;

        internal readonly List<LevelCrossingItem> Items;
        internal readonly float WarningTime;
        internal readonly float MinimumDistance;
        public readonly WorldPosition Position;
        public readonly int[] TrackItemIds;
        public readonly int[] RoadItemIds;

        readonly object stateLock = new object();
        float WarningElapsedSeconds;
        LevelCrossingControlMode controlMode = LevelCrossingControlMode.Automatic;
        bool isWarning;
        bool isClosed;
        public bool IsWarning { get { lock (stateLock) return isWarning; } }
        public bool IsClosed { get { lock (stateLock) return isClosed; } }
        public LevelCrossingControlMode ControlMode { get { lock (stateLock) return controlMode; } }

        // A stable route-local identifier for dispatcher lists and logs.
        public string Id
        {
            get { return "TR:" + String.Join("+", TrackItemIds.Select(id => id.ToString()).ToArray()); }
        }

        public LevelCrossing(WorldPosition position, IEnumerable<LevelCrossingItem> items, int[] trackItemIds, int[] roadItemIds, float warningTime, float minimumDistance)
        {
            Position = position;
            Items = new List<LevelCrossingItem>(items);
            TrackItemIds = trackItemIds ?? new int[0];
            RoadItemIds = roadItemIds ?? new int[0];
            WarningTime = warningTime;
            MinimumDistance = minimumDistance;
            foreach (var item in Items)
                item.CrossingGroup = this;
        }

        public bool SetAutomatic()
        {
            lock (stateLock)
            {
                controlMode = LevelCrossingControlMode.Automatic;
                WarningElapsedSeconds = 0;
                isWarning = false;
                isClosed = false;
                return true;
            }
        }

        public bool SetManualClosed()
        {
            lock (stateLock)
            {
                controlMode = LevelCrossingControlMode.ManualClosed;
                isWarning = false;
                isClosed = true;
                return true;
            }
        }

        // Opening is refused while a train/consist is detected in this crossing's activation zone.
        public bool TrySetManualOpen()
        {
            lock (stateLock)
            {
                if (HasApproachingTrainLocked)
                    return false;
                controlMode = LevelCrossingControlMode.ManualOpen;
                WarningElapsedSeconds = 0;
                isWarning = false;
                isClosed = false;
                return true;
            }
        }

        bool HasApproachingTrainLocked
        {
            get
            {
                foreach (var item in Items)
                    if (item.Trains.Count > 0 || item.StaticConsists.Count > 0)
                        return true;
                return false;
            }
        }

        // Called on the simulation updater thread, once per crossing group per update.
        // The same state lock is used by dispatcher commands and viewer animation reads.
        internal void UpdateState(float elapsedClockSeconds)
        {
            lock (stateLock)
            {
                if (controlMode == LevelCrossingControlMode.ManualClosed)
                {
                    isWarning = false;
                    isClosed = true;
                    return;
                }

                if (!HasApproachingTrainLocked)
                {
                    WarningElapsedSeconds = 0;
                    isWarning = false;
                    isClosed = false;
                    return;
                }

                // A train approaching after a manual-open command returns the crossing to automatic protection.
                if (controlMode == LevelCrossingControlMode.ManualOpen)
                    controlMode = LevelCrossingControlMode.Automatic;

                if (!isClosed)
                {
                    WarningElapsedSeconds = Math.Min(
                        DispatcherWarningDurationSeconds,
                        WarningElapsedSeconds + Math.Max(0, elapsedClockSeconds));
                    isWarning = WarningElapsedSeconds < DispatcherWarningDurationSeconds;
                    isClosed = !isWarning;
                }
            }
        }

        // The viewer uses this state to start the gate-closing animation.
        // Manual dispatcher closure is an explicit gate command, not train detection.
        // Keep it as a first-class animation state so the gate cannot be reopened
        // by an automatic train-presence update while ManualClosed is selected.
        public bool IsGateClosed
        {
            get { lock (stateLock) return controlMode == LevelCrossingControlMode.ManualClosed || isClosed; }
        }

        // Retained for existing callers which use this property as a crossing demand.
        public bool HasTrain
        {
            get { lock (stateLock) return controlMode == LevelCrossingControlMode.ManualClosed || isClosed; }
        }
    }
}
