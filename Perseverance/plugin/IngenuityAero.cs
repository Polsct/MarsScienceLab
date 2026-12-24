// Pure aerodynamic thrust and attitude-control calculation for Ingenuity, shared by ModuleIngenuity and offline tests.
using System;
using UnityEngine;

namespace MSLPerseverance
{
    internal static class IngenuityAero
    {
        // Coaxial thrust available at this rotor speed and air density, kN.
        internal static float ThrustCap(float atRpm, double rho, float rotorRadius, float ctMax)
        {
            float tip = atRpm * 2f * Mathf.PI / 60f * rotorRadius;
            return (float)(2.0 * ctMax * rho * Math.PI * rotorRadius * rotorRadius * tip * tip / 1000.0);
        }

        // Commanded rotor thrust (kN) and aerodynamic attitude acceleration (rad/s^2); returns false in vacuum (cap <= 0).
        internal static bool ComputeControl(
            float rpm, float rpmHover, float cap, float req, float weight, bool powered, bool landed,
            Vector3 heliUp, Vector3 dir, Vector3 angularVelocity, float yawRateCmd,
            out float thrust, out Vector3 alpha)
        {
            float authority = Mathf.Clamp01(rpm / rpmHover);
            authority *= authority;
            thrust = powered && authority > 0.5f ? Mathf.Clamp(req, 0f, cap) : 0f;
            float aero = weight > 0f ? Mathf.Clamp01(cap / weight) : 0f;
            float attAuthority = authority * aero;
            if (cap > 0f && (thrust > 0f || (!landed && rpm > 1f)))
            {
                Vector3 wCmd = Vector3.ClampMagnitude(Vector3.Cross(heliUp, dir) * 4f, 2f) + heliUp * yawRateCmd;
                alpha = Vector3.ClampMagnitude((wCmd - angularVelocity) * 8f, 8f * attAuthority);
                return true;
            }
            alpha = Vector3.zero;
            return false;
        }
    }
}
