#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CustomTouchpad;

public interface IThreeFingerMouseOutput
{
    void LeftDown();
    void MoveBy(int dx, int dy);
    void LeftUp();
}

internal sealed class NativeThreeFingerMouseOutput : IThreeFingerMouseOutput
{
    public void LeftDown() => SendMouse(MOUSEEVENTF_LEFTDOWN, 0, 0);
    public void MoveBy(int dx, int dy) => SendMouse(MOUSEEVENTF_MOVE, dx, dy);
    public void LeftUp() => SendMouse(MOUSEEVENTF_LEFTUP, 0, 0);

    private static void SendMouse(uint flags, int dx, int dy)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new INPUTUNION
            {
                mi = new MOUSEINPUT
                {
                    dx = dx,
                    dy = dy,
                    mouseData = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }
}

/// <summary>
/// macOS tarzı 3 parmakla pencere/metin sürükleme + 400 ms devamlı sürükleme (Locking Drag) motoru.
/// </summary>
public sealed class ThreeFingerDragEngine
{
    private enum DragState { Idle, Pending3, Dragging, Locking }

    private readonly IThreeFingerMouseOutput _output;
    private DragState _state = DragState.Idle;
    private bool _buttonHeld;
    private float _anchorX, _anchorY;
    private float _lastX, _lastY;
    private float _remX, _remY;
    private long _lockStartedMs;
    private long _staggerStartMs = -1;

    public float DragStartUnits { get; set; } = 12f;
    public int LockingDragMs { get; set; } = 400;
    public int LiftGraceMs { get; set; } = 110;
    public float GainX { get; set; } = 1.0f;
    public float GainY { get; set; } = 1.0f;

    public bool IsActive => _state != DragState.Idle;
    public bool IsButtonHeld => _buttonHeld;

    public ThreeFingerDragEngine(IThreeFingerMouseOutput output)
    {
        _output = output ?? throw new ArgumentNullException(nameof(output));
    }

    public bool Process(TouchpadReport? frame, long nowMs)
    {
        if (frame == null || !frame.IsCompleteFrame)
            return IsActive;

        int limit = frame.Contacts == null ? 0 : Math.Clamp(frame.ContactCount, 0, frame.Contacts.Count);
        var touching = new List<TouchpadContact>(4);
        var seen = new HashSet<int>();
        bool hasPalm = false;

        if (frame.Contacts != null)
        {
            for (int i = 0; i < limit; i++)
            {
                var c = frame.Contacts[i];
                if (c == null || !c.IsTouching) continue;
                if (!c.IsConfident) { hasPalm = true; break; }
                if (seen.Add(c.ContactId)) touching.Add(c);
            }
        }

        if (hasPalm || touching.Count >= 4)
        {
            ForceRelease(hasPalm ? "palm" : "4-or-more-fingers");
            return false;
        }

        if (_state == DragState.Idle)
        {
            if (touching.Count != 3) return false;
            var (cx, cy) = CenterOf(touching);
            _anchorX = cx;
            _anchorY = cy;
            _lastX = cx;
            _lastY = cy;
            _remX = 0f;
            _remY = 0f;
            _staggerStartMs = -1;
            _state = DragState.Pending3;
            return true;
        }

        if (_state == DragState.Pending3)
        {
            if (touching.Count != 3)
            {
                _state = DragState.Idle;
                return false;
            }
            var (cx, cy) = CenterOf(touching);
            float adx = cx - _anchorX;
            float ady = cy - _anchorY;
            if (MathF.Sqrt(adx * adx + ady * ady) >= DragStartUnits)
            {
                _output.LeftDown();
                _buttonHeld = true;
                _state = DragState.Dragging;
                EmitMove(adx, ady);
            }
            _lastX = cx;
            _lastY = cy;
            return true;
        }

        if (_state == DragState.Dragging)
        {
            if (touching.Count == 3)
            {
                var (cx, cy) = CenterOf(touching);
                EmitMove(cx - _lastX, cy - _lastY);
                _lastX = cx;
                _lastY = cy;
                _staggerStartMs = -1;
                return true;
            }

            if (touching.Count == 0)
            {
                _state = DragState.Locking;
                _lockStartedMs = nowMs;
                _staggerStartMs = -1;
                return true;
            }

            // 1 veya 2 parmak: parmakların kalkış/iniş asenkronizasyonu için kısa tölerans
            if (_staggerStartMs < 0) _staggerStartMs = nowMs;
            if (nowMs - _staggerStartMs > LiftGraceMs)
            {
                ForceRelease("stagger-timeout");
                return false;
            }
            return true;
        }

        // DragState.Locking
        if (nowMs - _lockStartedMs >= LockingDragMs)
        {
            ForceRelease("lock-timeout");
            return false;
        }

        if (touching.Count == 3)
        {
            var (cx, cy) = CenterOf(touching);
            _lastX = cx;
            _lastY = cy;
            _staggerStartMs = -1;
            _state = DragState.Dragging;
            return true;
        }

        if (touching.Count is 1 or 2)
        {
            ForceRelease("single-touch");
            return false;
        }

        return true;
    }

    public void Tick(long nowMs)
    {
        if (_state == DragState.Locking && nowMs - _lockStartedMs >= LockingDragMs)
            ForceRelease("lock-timeout");
        else if (_state == DragState.Dragging && _staggerStartMs >= 0 && nowMs - _staggerStartMs > LiftGraceMs)
            ForceRelease("stagger-timeout");
    }

    public void ForceRelease(string reason)
    {
        if (_buttonHeld)
        {
            _output.LeftUp();
            _buttonHeld = false;
        }
        _state = DragState.Idle;
        _remX = 0f;
        _remY = 0f;
        _staggerStartMs = -1;
    }

    private void EmitMove(float rawDx, float rawDy)
    {
        _remX += rawDx * GainX;
        _remY += rawDy * GainY;
        int mx = (int)MathF.Truncate(_remX);
        int my = (int)MathF.Truncate(_remY);
        _remX -= mx;
        _remY -= my;
        if (mx != 0 || my != 0)
            _output.MoveBy(mx, my);
    }

    private static (float X, float Y) CenterOf(List<TouchpadContact> touching)
    {
        float sx = 0f, sy = 0f;
        for (int i = 0; i < touching.Count; i++)
        {
            sx += touching[i].Point.X;
            sy += touching[i].Point.Y;
        }
        float n = touching.Count;
        return (sx / n, sy / n);
    }
}
