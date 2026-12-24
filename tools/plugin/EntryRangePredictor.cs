// Numerical range predictor; vessel invariants are snapshotted once per bank search.
using System;

namespace MSLAeroshell
{
    public struct EntryRangeState
    {
        public double Radius, GravityParameter, AtmosphereDepth, Altitude, Speed, Gamma;
        public double Mass, Ballast, ReferenceArea, Cd, LiftDrag;
        public bool AutoRelease;
        public double ReleaseSpeed;   // m/s, entry balance masses leave below this (ModuleMSLEntryGuidance.entryMassReleaseSpeed)
        public double HeadingSpeed;   // m/s, bank held below this is the heading-alignment one (headingAlignmentSpeed; 0 = 1100)
        // Bank search only (not the nominal target / pre-bank): drag from the Cd(v) table below instead of the flight Cd,
        // and the L/D(v) table once the entry balance masses are gone instead of no lift.
        public bool AeroTable;
    }

    public static class EntryRangePredictor
    {
        static readonly double HeadingBankCos = Math.Cos(30 * Math.PI / 180);
        // [GAME] MSL stack under RSS + FAR, inverted from mpc_20261216 flight telemetry (Stack/docs/ENTRY_GUIDANCE_20261216.md);
        // a new aeroshell configuration needs a new inversion. Speeds descending; outside the ends the end value holds.
        // With balance masses (v >= 800 m/s): Cd for the full entry mass.
        static readonly double[] TrimV = { 5850, 5800, 5750, 5700, 5650, 5600, 5500, 1700, 1600, 1500, 1450, 1400, 1350, 1300, 1250, 1200, 1150, 1100, 1050, 1000, 950, 900, 850, 800 };
        static readonly double[] TrimCd = { 1.7227, 1.7698, 1.6167, 1.5890, 1.5885, 1.5891, 1.5935, 1.7968, 1.8345, 1.8619, 1.8750, 1.8854, 1.8925, 1.8973, 1.8947, 1.8881, 1.8758, 1.8597, 1.8583, 1.8954, 1.9539, 2.0320, 2.1343, 2.2209 };
        // Balance masses released (v < 800 m/s): Cd and L/D; the predictor used the flight Cd (~1.87) and no lift here,
        // 45-60 % too little drag, the ~5 km long landings of that series.
        static readonly double[] CleanV = { 750, 700, 650, 600, 550, 500, 450, 400 };
        static readonly double[] CleanCd = { 2.6603, 2.8165, 2.9152, 2.9826, 3.0065, 2.9913, 2.8992, 2.8450 };
        static readonly double[] CleanLD = { 0.0683, 0.0954, 0.1023, 0.1069, 0.1075, 0.1086, 0.1040, 0.1036 };
        static double Lookup(double[] xs, double[] ys, double x)
        {
            if (x >= xs[0]) return ys[0];
            for (int i = 1; i < xs.Length; i++)
                if (x >= xs[i]) return ys[i - 1] + (xs[i - 1] - x) / (xs[i - 1] - xs[i]) * (ys[i] - ys[i - 1]);
            return ys[ys.Length - 1];
        }
        public static double Predict(EntryRangeState state, double bank, Func<double, double> densityAtAltitude)
        { bool down; return Predict(state, bank, densityAtAltitude, out down); }
        // down: the flight reached the end of the entry; false = still flying at the step limit (800 s) or skipped out,
        // and the distance is only the part flown so far
        public static double Predict(EntryRangeState state, double bank, Func<double, double> densityAtAltitude, out bool down)
        {
            double h = state.Altitude, v = Math.Max(1, state.Speed), r = state.Radius + h, gamma = state.Gamma;
            double distance = 0, mass = state.Mass, ballast = state.Ballast;
            double cosBank = Math.Cos(bank * Math.PI / 180), dt = .5, headingSpeed = state.HeadingSpeed > 0 ? state.HeadingSpeed : 1100;
            for (int i = 0; i < 1600 && v > 450 && h > 1000; i++)
            {
                double density = densityAtAltitude(h);
                if (state.AutoRelease && v < state.ReleaseSpeed && ballast > 0) { mass -= ballast; ballast = 0; }
                bool clean = ballast <= 0 && v < 800;
                double cd = !state.AeroTable ? state.Cd : clean ? Lookup(CleanV, CleanCd, v) : Lookup(TrimV, TrimCd, v);
                double drag = .5 * density * v * v * state.ReferenceArea * cd / mass;
                double g = state.GravityParameter / (r * r);
                double sinGamma = Math.Sin(gamma), cosGamma = Math.Cos(gamma);
                double dv = -drag - g * sinGamma;
                double liftDrag = ballast > 0 ? state.LiftDrag : state.AeroTable && v < 800 ? Lookup(CleanV, CleanLD, v) : 0;
                double verticalBank = v > headingSpeed ? cosBank : HeadingBankCos;
                double dg = liftDrag * drag * verticalBank / v + (v / r - g / v) * cosGamma;
                distance += v * cosGamma * dt * state.Radius / r;
                h += v * sinGamma * dt; v = Math.Max(1, v + dv * dt); gamma += dg * dt; r = state.Radius + h;
                if (h > state.AtmosphereDepth * 2 && gamma > 0) break;
            }
            down = v <= 450 || h <= 1000;
            return distance;
        }
    }
}
