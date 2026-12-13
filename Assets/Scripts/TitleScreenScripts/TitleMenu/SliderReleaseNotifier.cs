using System;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Reports when the pointer lets go of the object it sits on, and whether it is held down now. Put it
/// on a Slider's own object: pointer events go to every handler on the object that was pressed.
/// </summary>
public class SliderReleaseNotifier : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
{
    public event Action Released;

    public bool IsHeld { get; private set; }

    public void OnPointerDown(PointerEventData eventData)
    {
        IsHeld = true;
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        IsHeld = false;
        Released?.Invoke();
    }

    // A panel closed mid-drag never gets its pointer up.
    private void OnDisable()
    {
        IsHeld = false;
    }
}
