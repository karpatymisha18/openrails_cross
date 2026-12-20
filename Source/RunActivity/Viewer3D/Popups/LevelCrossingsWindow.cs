// COPYRIGHT 2026 by the Open Rails project.
// This file is part of Open Rails and is distributed under the GNU General Public License.

using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Orts.Simulation;
using ORTS.Common;

namespace Orts.Viewer3D.Popups
{
    /// <summary>Dispatcher control panel for route level crossings.</summary>
    public class LevelCrossingsWindow : Window
    {
        public LevelCrossingsWindow(WindowManager owner)
            : base(owner, Window.DecorationSize.X + owner.TextFontDefault.Height * 78,
                  Window.DecorationSize.Y + owner.TextFontDefault.Height * 24, "Level Crossing Control (Ctrl+Shift+X)")
        {
        }

        protected override ControlLayout Layout(ControlLayout layout)
        {
            var vbox = base.Layout(layout).AddLayoutVertical();
            var crossings = Owner.Viewer.Simulator.LevelCrossings?.GetCrossings();
            var header = vbox.AddLayoutHorizontalLineOfText();
            header.Add(new Label(header.RemainingWidth, header.RemainingHeight,
                "UID / Track TrItemID                         Road TrItemID                         State / Mode"));
            vbox.AddHorizontalSeparator();

            if (crossings == null || crossings.Count == 0)
            {
                var emptyStateCrossings = Owner.Viewer.Simulator.LevelCrossings;
                var emptyStateTrackItems = emptyStateCrossings?.TrackCrossingItems;
                var emptyStateRoadItems = emptyStateCrossings?.RoadCrossingItems;
                var unlinkedTrackItems = emptyStateTrackItems == null ? 0 :
                    emptyStateTrackItems.Count(item => item.Value != null && item.Value.CrossingGroup == null);

                if (unlinkedTrackItems > 0)
                {
                    vbox.Add(new Label(vbox.RemainingWidth, vbox.RemainingHeight,
                        "Route database crossings: " + unlinkedTrackItems +
                        " rail TrItem entries. Scenery links are not loaded yet."));
                    vbox.Add(new Label(vbox.RemainingWidth, vbox.RemainingHeight,
                        "Road crossing TrItem entries: " + (emptyStateRoadItems == null ? 0 : emptyStateRoadItems.Count) +
                        ". Physical crossing groups appear when their LevelCrossingObj scenery is loaded."));
                    var unlinkedScroll = vbox.AddLayoutScrollboxVertical(vbox.RemainingWidth);
                    foreach (var item in emptyStateTrackItems.Where(item => item.Value != null && item.Value.CrossingGroup == null)
                        .OrderBy(item => item.Key))
                    {
                        unlinkedScroll.Add(new Label(unlinkedScroll.RemainingWidth, unlinkedScroll.RemainingHeight,
                            "Unlinked rail crossing TrItemID: " + item.Key +
                            "   TrackNode: " + item.Value.TrackIndex, LabelAlignment.Left));
                    }
                    return vbox;
                }

                vbox.Add(new Label(vbox.RemainingWidth, vbox.RemainingHeight,
                    "No rail trXING entries were found in the route TDB."));
                vbox.Add(new Label(vbox.RemainingWidth, vbox.RemainingHeight,
                    "Road trXING entries: " + (emptyStateRoadItems == null ? 0 : emptyStateRoadItems.Count)));
                return vbox;
            }

            var scroll = vbox.AddLayoutScrollboxVertical(vbox.RemainingWidth);
            foreach (var crossing in crossings)
            {
                var row = scroll.AddLayoutVertical();
                var title = row.AddLayoutHorizontalLineOfText();
                var trackIds = String.Join(", ", crossing.TrackItemIds.Select(id => id.ToString()).ToArray());
                var roadIds = String.Join(", ", crossing.RoadItemIds.Select(id => id.ToString()).ToArray());
                title.Add(new Label(title.RemainingWidth, title.RemainingHeight,
                    crossing.Id + "   Track: " + trackIds + "   Road: " + roadIds, LabelAlignment.Left));

                var controls = row.AddLayoutHorizontalLineOfText();
                var state = crossing.IsWarning ? "WARNING (10 s)" : crossing.IsClosed ? "CLOSED" : "OPEN";
                var mode = crossing.ControlMode == LevelCrossingControlMode.Automatic ? "AUTO" :
                    crossing.ControlMode == LevelCrossingControlMode.ManualOpen ? "MANUAL OPEN" : "MANUAL CLOSED";
                var stateLabel = new Label(Owner.TextFontDefault.Height * 22, controls.RemainingHeight,
                    state + " / " + mode, LabelAlignment.Left);
                stateLabel.Color = crossing.IsClosed ? Color.Red : crossing.IsWarning ? Color.Yellow : Color.LightGreen;
                controls.Add(stateLabel);

                var auto = new Label(Owner.TextFontDefault.Height * 9, controls.RemainingHeight, "[ AUTO ]");
                auto.Color = Color.LightBlue;
                auto.Click += (control, point) =>
                {
                    crossing.SetAutomatic();
                    Owner.Viewer.MessagesWindow.AddMessage("Crossing " + crossing.Id + ": automatic mode selected.", 5);
                    Layout();
                };
                controls.Add(auto);

                var open = new Label(Owner.TextFontDefault.Height * 10, controls.RemainingHeight, "[ OPEN ]");
                open.Color = Color.LightGreen;
                open.Click += (control, point) =>
                {
                    if (!crossing.TrySetManualOpen())
                        Owner.Viewer.MessagesWindow.AddMessage("Cannot open crossing " + crossing.Id + ": train detected in its activation zone.", 5);
                    else
                        Owner.Viewer.MessagesWindow.AddMessage("Crossing " + crossing.Id + ": manual open selected.", 5);
                    Layout();
                };
                controls.Add(open);

                var close = new Label(Owner.TextFontDefault.Height * 11, controls.RemainingHeight, "[ CLOSE ]");
                close.Color = Color.OrangeRed;
                close.Click += (control, point) =>
                {
                    crossing.SetManualClosed();
                    Owner.Viewer.MessagesWindow.AddMessage("Crossing " + crossing.Id + ": manual close selected.", 5);
                    Layout();
                };
                controls.Add(close);
                row.AddHorizontalSeparator();
            }

            // Show every TDB rail trXING entry, including entries whose WORLD
            // LevelCr object has not been streamed into the 3D scene yet.
            var levelCrossings = Owner.Viewer.Simulator.LevelCrossings;
            var trackItems = levelCrossings?.TrackCrossingItems;
            var roadItems = levelCrossings?.RoadCrossingItems;
            var unlinkedItems = trackItems == null ? new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<int, LevelCrossingItem>>() :
                trackItems.Where(item => item.Value != null && item.Value.CrossingGroup == null)
                    .OrderBy(item => item.Key).ToList();
            if (unlinkedItems.Count > 0)
            {
                vbox.Add(new Label(vbox.RemainingWidth, vbox.RemainingHeight,
                    "Not linked to a loaded WORLD crossing object: " + unlinkedItems.Count +
                    " rail TrItem entries (road trXING entries: " + (roadItems == null ? 0 : roadItems.Count) + ")."));
                var unlinkedScroll = vbox.AddLayoutScrollboxVertical(vbox.RemainingWidth);
                foreach (var item in unlinkedItems)
                    unlinkedScroll.Add(new Label(unlinkedScroll.RemainingWidth, unlinkedScroll.RemainingHeight,
                        "Unlinked rail TrItemID: " + item.Key + "   TrackNode: " + item.Value.TrackIndex,
                        LabelAlignment.Left));
            }
            return vbox;
        }

        public override void PrepareFrame(ElapsedTime elapsedTime, bool updateFull)
        {
            base.PrepareFrame(elapsedTime, updateFull);
            if (updateFull && Visible)
                Layout();
        }
    }
}