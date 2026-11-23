using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Runtime UI Toolkit panels do not show tooltips by themselves; this shows
    /// an element's <see cref="VisualElement.tooltip"/> next to the pointer
    /// after a short hover.
    /// </summary>
    public static class Tooltips
    {
        const long DelayMs = 450;

        public static void Enable(VisualElement root)
        {
            var bubble = new Label();
            bubble.pickingMode = PickingMode.Ignore;
            // Its look is .os-tooltip in Common.uss; only where it shows, and whether, is set here.
            bubble.AddToClassList("os-tooltip");
            bubble.style.display = DisplayStyle.None;
            root.Add(bubble);

            VisualElement hovered = null;
            Vector2 pointer = default;
            IVisualElementScheduledItem pending = null;

            void Hide()
            {
                pending?.Pause();
                bubble.style.display = DisplayStyle.None;
            }

            root.RegisterCallback<PointerMoveEvent>(e =>
            {
                pointer = e.position;
                VisualElement target = e.target as VisualElement;
                while (target != null && string.IsNullOrEmpty(target.tooltip))
                {
                    target = target.parent;
                }

                if (target == hovered)
                {
                    return;
                }

                hovered = target;
                Hide();
                if (hovered == null)
                {
                    return;
                }

                pending = root.schedule.Execute(() =>
                {
                    if (hovered == null || hovered.panel == null)
                    {
                        return;
                    }

                    bubble.text = hovered.tooltip;
                    bubble.style.display = DisplayStyle.Flex;
                    bubble.BringToFront();
                    Vector2 local = root.WorldToLocal(pointer);
                    float x = Mathf.Min(local.x + 14f, root.layout.width - 370f);
                    float y = local.y + 20f;
                    if (y > root.layout.height - 60f)
                    {
                        y = local.y - 40f;
                    }

                    bubble.style.left = Mathf.Max(4f, x);
                    bubble.style.top = y;
                }).StartingIn(DelayMs);
            }, TrickleDown.TrickleDown);

            root.RegisterCallback<PointerDownEvent>(_ => Hide(), TrickleDown.TrickleDown);
            root.RegisterCallback<PointerLeaveEvent>(_ => { hovered = null; Hide(); });
        }
    }
}
