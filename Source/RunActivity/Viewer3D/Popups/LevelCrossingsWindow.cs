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
                  Window.DecorationSize.Y + owner.TextFontDefault.Height * 24, "Level Crossing Control")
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
                vbox.Add(new Label(vbox.RemainingWidth, vbox.RemainingHeight, "No level crossings found in this route."));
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
                auto.Click += (control, point) => { crossing.SetAutomatic(); Layout(); };
                controls.Add(auto);

                var open = new Label(Owner.TextFontDefault.Height * 10, controls.RemainingHeight, "[ OPEN ]");
                open.Color = Color.LightGreen;
                open.Click += (control, point) =>
                {
                    if (!crossing.TrySetManualOpen())
                        Owner.Viewer.MessagesWindow.AddMessage("Cannot open crossing: train detected in its activation zone.", 5);
                    Layout();
                };
                controls.Add(open);

                var close = new Label(Owner.TextFontDefault.Height * 11, controls.RemainingHeight, "[ CLOSE ]");
                close.Color = Color.OrangeRed;
                close.Click += (control, point) => { crossing.SetManualClosed(); Layout(); };
                controls.Add(close);
                row.AddHorizontalSeparator();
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