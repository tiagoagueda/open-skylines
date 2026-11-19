using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Simulation;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using OpenSkylines.Presentation.Tools;

namespace OpenSkylines.Presentation
{
    /// <summary>
    /// Keyboard controls for time until the first game UI exists:
    /// Space pauses, period and comma speed up and slow down (1x, 2x, 4x), F6 cycles the calendar
    /// pace (1 hour of play = 1 day, 1 week, 1 month).
    /// </summary>
    public sealed class GameSpeedControls : MonoBehaviour
    {
        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard == null)
            {
                return;
            }

            if (keyboard.spaceKey.wasPressedThisFrame)
            {
                GameSpeed.TogglePause();
            }

            if (keyboard.periodKey.wasPressedThisFrame)
            {
                GameSpeed.Step(+1);
            }

            if (keyboard.commaKey.wasPressedThisFrame)
            {
                GameSpeed.Step(-1);
            }

            if (keyboard.f6Key.wasPressedThisFrame && TryGetPace(out CalendarPace pace))
            {
                CalendarPace next = pace switch
                {
                    CalendarPace.DayPerHour => CalendarPace.WeekPerHour,
                    CalendarPace.WeekPerHour => CalendarPace.MonthPerHour,
                    _ => CalendarPace.DayPerHour,
                };
                CommandQueue.Enqueue(new SetCalendarPaceCommand(next));
            }
        }

        static bool TryGetPace(out CalendarPace pace)
        {
            pace = GameCalendar.DefaultPace;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            using EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return false;
            }

            pace = clock.Pace;
            return true;
        }
    }
}
