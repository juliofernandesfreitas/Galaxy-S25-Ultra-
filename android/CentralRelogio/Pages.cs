using Android.Animation;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using AColor = Android.Graphics.Color;
using AView = Android.Views.View;

namespace CentralRelogio;

/// <summary>Página quadrada de fundo preto, com toque curto e toque longo.</summary>
abstract class RoundPage : AView
{
    protected readonly HudState St;
    protected readonly Paint P = new(PaintFlags.AntiAlias);
    float _dx, _dy;
    bool _moved, _long;
    int _gen;
    readonly int _slop;

    protected RoundPage(Context ctx, HudState st) : base(ctx)
    {
        St = st;
        _slop = ViewConfiguration.Get(ctx)!.ScaledTouchSlop;
        Clickable = true;
    }

    protected override void OnMeasure(int wSpec, int hSpec)
    {
        int w = MeasureSpec.GetSize(wSpec);
        SetMeasuredDimension(w, w);
    }

    protected virtual void OnTap(float x, float y) { }
    protected virtual void OnLongPress() { }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null) return false;
        switch (e.Action)
        {
            case MotionEventActions.Down:
                _dx = e.GetX(); _dy = e.GetY(); _moved = _long = false;
                int g = ++_gen;
                PostDelayed(() => { if (g == _gen && !_moved) { _long = true; Hud.Haptic(this, true); OnLongPress(); } }, 600);
                return true;
            case MotionEventActions.Move:
                if (Math.Abs(e.GetX() - _dx) > _slop || Math.Abs(e.GetY() - _dy) > _slop) _moved = true;
                return true;
            case MotionEventActions.Up:
                _gen++;
                if (!_moved && !_long) OnTap(e.GetX(), e.GetY());
                return true;
            case MotionEventActions.Cancel:
                _gen++;
                return true;
        }
        return base.OnTouchEvent(e);
    }

    protected static float Ease(float cur, float target, ref bool moving)
    {
        float d = target - cur;
        if (Math.Abs(d) < 0.004f) return target;
        moving = true;
        return cur + d * 0.2f;
    }
}

/// <summary>Três páginas lado a lado, arrastadas com o dedo. Arrastar para a direita na primeira página sai do app.</summary>
sealed class PagerLayout : FrameLayout
{
    readonly List<AView> _pages = new();
    readonly int _slop;
    float _downX, _downY;
    bool _dragging;
    ValueAnimator? _anim;
    public float Pos;
    public int Index;
    public Action? Moved, Dismiss;
    public int Count => _pages.Count;

    public PagerLayout(Context ctx) : base(ctx) { _slop = ViewConfiguration.Get(ctx)!.ScaledTouchSlop; }

    public void Add(AView page)
    {
        _pages.Add(page);
        AddView(page, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    protected override void OnSizeChanged(int w, int h, int ow, int oh) { base.OnSizeChanged(w, h, ow, oh); Apply(); }

    void Apply()
    {
        for (int i = 0; i < _pages.Count; i++) _pages[i].TranslationX = (i - Pos) * Width;
        Moved?.Invoke();
    }

    public override bool OnInterceptTouchEvent(MotionEvent? e)
    {
        if (e == null) return false;
        switch (e.Action)
        {
            case MotionEventActions.Down:
                _downX = e.GetX(); _downY = e.GetY(); _dragging = false;
                break;
            case MotionEventActions.Move:
                float dx = e.GetX() - _downX, dy = e.GetY() - _downY;
                if (!_dragging && Math.Abs(dx) > _slop * 1.5f && Math.Abs(dx) > Math.Abs(dy) * 1.2f)
                {
                    _dragging = true;
                    _anim?.Cancel();
                    _dragFrom = Index;
                    Parent?.RequestDisallowInterceptTouchEvent(true);
                }
                break;
        }
        return _dragging;
    }

    int _dragFrom;

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null) return false;
        switch (e.Action)
        {
            case MotionEventActions.Down:
                _downX = e.GetX(); _downY = e.GetY();
                return true;
            case MotionEventActions.Move:
                if (_dragging)
                {
                    Pos = Math.Clamp(_dragFrom - (e.GetX() - _downX) / Width, -0.3f, _pages.Count - 1 + 0.3f);
                    Apply();
                }
                return true;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                if (!_dragging) return true;
                _dragging = false;
                float moved = Pos - _dragFrom;
                int target = _dragFrom + (moved > 0.18f ? 1 : moved < -0.18f ? -1 : 0);
                if (target < 0 && moved < -0.18f && e.Action == MotionEventActions.Up) { Dismiss?.Invoke(); target = 0; }
                GoTo(Math.Clamp(target, 0, _pages.Count - 1), true);
                return true;
        }
        return base.OnTouchEvent(e);
    }

    public void GoTo(int i, bool animate)
    {
        Index = i;
        _anim?.Cancel();
        if (!animate) { Pos = i; Apply(); return; }
        var a = ValueAnimator.OfFloat(Pos, i)!;
        a.SetDuration(220);
        a.SetInterpolator(new DecelerateInterpolator());
        a.Update += (_, _) => { Pos = (float)a.AnimatedValue!; Apply(); };
        _anim = a;
        a.Start();
    }
}

/// <summary>Três pontos no pé do visor mostrando em que tela está (acompanham o arrasto).</summary>
sealed class DotsView : AView
{
    readonly PagerLayout _pager;
    readonly HudState _st;
    readonly Paint _p = new(PaintFlags.AntiAlias);

    public DotsView(Context ctx, PagerLayout pager, HudState st) : base(ctx) { _pager = pager; _st = st; Clickable = false; }

    protected override void OnDraw(Canvas canvas)
    {
        if (_st.Clean) return;
        float w = Width, gap = w * 0.05f, y = w * 0.945f, r = w * 0.0105f;
        _p.SetStyle(Paint.Style.Fill);
        for (int i = 0; i < _pager.Count; i++)
        {
            float k = Math.Clamp(1 - Math.Abs(_pager.Pos - i), 0, 1);
            _p.Color = k > 0.5f ? Pal.Accent : Pal.Line;
            canvas.DrawCircle(w / 2 + (i - (_pager.Count - 1) / 2f) * gap, y, r * (1 + 0.6f * k), _p);
        }
    }
}
