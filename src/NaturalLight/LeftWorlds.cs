using UnityEngine;

namespace NaturalLight
{
    /// <summary>
    /// The shade of a world left behind. (Since 0.15.2.)
    ///
    /// The game marks a world's ground as active while a craft is near it. At a change of scene it takes that ground down but leaves the mark
    /// on, until the ground is started again. EVE's shades of worlds upon each other (its CelestialShadows) are laid over the whole picture
    /// for every world so marked: after a trip to the Mun, back at the launch pad by night, the Mun's was still laid, and in it everything
    /// stood in Kerbin's own shadow. All but the grating under the rocket was black, the floodlights' light with it, until the game was
    /// closed (measured on 2026-12-30: the rocket 145 of 255 before the trip, 18 after it, 147 with the mark taken off).
    ///
    /// A ground that is neither alive nor started is not active, and its mark is taken off: as the game does itself as it next starts it.
    /// </summary>
    static class LeftWorlds
    {
        static float next;

        /// <summary>Every two seconds or so, and soon after a scene has begun.</summary>
        public static void Look()
        {
            float now = Time.realtimeSinceStartup;
            if (now < next) return;
            next = now + 2f;
            var worlds = FlightGlobals.Bodies;
            if (worlds == null) return;
            CelestialBody here = FlightGlobals.currentMainBody;
            for (int i = 0; i < worlds.Count; i++)
            {
                PQS ground = worlds[i] != null ? worlds[i].pqsController : null;
                if (ground == null || !ground.isActive || ground.isAlive || ground.isStarted || worlds[i] == here) continue;
                ground.isActive = false;
                Keystone.Kit.Log("Natural Light", worlds[i].bodyName + " was still marked as near: taken off.");
            }
        }
    }
}
