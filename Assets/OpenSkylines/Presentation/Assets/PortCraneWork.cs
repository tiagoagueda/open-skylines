using OpenSkylines.Simulation.Transport;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Tells the port cranes' moving parts (#390, <see cref="CraneParts.Source"/>)
    /// whether a ship is being worked at their quay (issue #213,
    /// <see cref="PortSession.CraneWork"/>): the boom comes down while a ship
    /// is booked at a berth of the crane's quay and rises when it sails.
    /// Until ships book berths (#214, #216) the cranes keep their own driver.
    /// Presentation only.
    /// </summary>
    public static class PortCraneWork
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Hook()
        {
            if (CraneParts.Source == null) CraneParts.Source = PortSession.CraneWork;
        }
    }
}
