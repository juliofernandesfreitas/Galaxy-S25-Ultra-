using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Runtime;
using Android.Speech;
using Android.Speech.Tts;
using Android.Views;
using Android.Widget;
using ControleVentoinhasMobile.Services;
using Color = Android.Graphics.Color;
using Button = Android.Widget.Button;
using TextToSpeech = Android.Speech.Tts.TextToSpeech;
using View = Android.Views.View;
using Orientation = Android.Widget.Orientation;

namespace ControleVentoinhasMobile;

/// <summary>
/// Comando de voz por cima de qualquer tela: ouve (reconhecimento de voz do próprio Android), faz no PC e
/// responde falando. Abre pelo ícone "Central Voz" (o Bixby e o Gemini abrem pelo nome: "Oi Bixby, abrir
/// Central Voz"), pelo ícone "Central Modo Jogo" (já faz o modo jogo), pelo atalho da cortina, pelo atalho do
/// ícone do app e por cventoinhas://comando?texto=... (Modos e Rotinas, automatizadores).
/// Declarada no AndroidManifest.xml (com os apelidos), por isso o Register.
/// </summary>
[Register("com.juliofreitas.controleventoinhas.VoiceActivity")]
public class VoiceActivity : Activity, TextToSpeech.IOnInitListener
{
    const int ListenRequest = 7;
    public const string ExtraText = "texto";
    static readonly Color Back = Color.ParseColor("#0A0F1A"), Border = Color.ParseColor("#38BDF8"),
        Text = Color.ParseColor("#F1F5F9"), Sub = Color.ParseColor("#94A3B8"), Good = Color.ParseColor("#10B981"), Bad = Color.ParseColor("#F85A64");

    TextView _heard = null!, _reply = null!, _state = null!;
    Button _again = null!;
    TextToSpeech? _tts;
    bool _ttsReady, _busy, _touched;
    string? _pendingSpeech;
    readonly Handler _handler = new(Looper.MainLooper!);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.SetBackgroundDrawable(new ColorDrawable(Color.Argb(120, 0, 0, 0)));
        SetContentView(BuildView());
        if (Preferences.Get("voz.falar", true)) _tts = new TextToSpeech(this, this);
        Start(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Start(intent);
    }

    void Start(Intent? intent)
    {
        string? text = intent?.GetStringExtra(ExtraText) ?? intent?.Data?.GetQueryParameter(ExtraText);
        // Ícone "Central Modo Jogo": já sabe o comando
        if (text == null && intent?.Component?.ClassName?.EndsWith(".ModoJogo", StringComparison.Ordinal) == true) text = "modo jogo";
        if (!string.IsNullOrWhiteSpace(text)) _ = RunAsync(text);
        else Listen();
    }

    View BuildView()
    {
        float dp = Resources!.DisplayMetrics!.Density;
        int P(float v) => (int)(v * dp);
        var root = new FrameLayout(this);
        root.Click += (_, _) => { if (!_busy) Finish(); };

        var card = new LinearLayout(this) { Orientation = Orientation.Vertical };
        card.SetPadding(P(20), P(18), P(20), P(16));
        var bg = new GradientDrawable();
        bg.SetColor(Back);
        bg.SetCornerRadius(P(14));
        bg.SetStroke(P(1.5f), Border);
        card.Background = bg;
        card.Click += (_, _) => _touched = true;   // não fecha ao tocar no cartão

        var title = new TextView(this) { Text = "CENTRAL DO PC  ·  VOZ", LetterSpacing = 0.12f };
        title.SetTextColor(Border);
        title.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
        title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _state = new TextView(this) { Text = "Ouvindo…" };
        _state.SetTextColor(Sub);
        _state.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
        _heard = new TextView(this);
        _heard.SetTextColor(Text);
        _heard.SetTextSize(Android.Util.ComplexUnitType.Sp, 22);
        _heard.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        _reply = new TextView(this);
        _reply.SetTextColor(Text);
        _reply.SetTextSize(Android.Util.ComplexUnitType.Sp, 17);
        _reply.SetPadding(0, P(8), 0, P(12));

        var buttons = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _again = NewButton("🎤  FALAR", Border, P);
        _again.Click += (_, _) => { _touched = true; Listen(); };
        var close = NewButton("FECHAR", Sub, P);
        close.Click += (_, _) => Finish();
        var lp = new LinearLayout.LayoutParams(0, P(48), 1) { RightMargin = P(10) };
        buttons.AddView(_again, lp);
        buttons.AddView(close, new LinearLayout.LayoutParams(0, P(48), 1));

        card.AddView(title);
        card.AddView(_state);
        card.AddView(_heard);
        card.AddView(_reply);
        card.AddView(buttons);
        var clp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom);
        clp.SetMargins(P(12), 0, P(12), P(28));
        root.AddView(card, clp);
        return root;
    }

    Button NewButton(string text, Color color, Func<float, int> P)
    {
        var b = new Button(this) { Text = text, LetterSpacing = 0.1f };
        b.SetTextColor(color);
        b.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        var d = new GradientDrawable();
        d.SetColor(Color.ParseColor("#070B14"));
        d.SetCornerRadius(P(4));
        d.SetStroke(P(1.5f), color);
        b.Background = d;
        return b;
    }

    void Listen()
    {
        if (_busy) return;
        _state.Text = "Ouvindo…";
        _heard.Text = "";
        _reply.Text = "Diga um comando, por exemplo: modo jogo.";
        _reply.SetTextColor(Sub);
        var i = new Intent(RecognizerIntent.ActionRecognizeSpeech);
        i.PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm);
        i.PutExtra(RecognizerIntent.ExtraLanguage, "pt-BR");
        i.PutExtra(RecognizerIntent.ExtraPrompt, "Central do PC: diga um comando");
        i.PutExtra(RecognizerIntent.ExtraMaxResults, 3);
        try { StartActivityForResult(i, ListenRequest); }
        catch (ActivityNotFoundException)
        {
            Show("Este celular não tem o reconhecimento de voz do Google. Instale o app Google ou use os botões da Central.", false);
        }
    }

    protected override void OnActivityResult(int requestCode, [GeneratedEnum] Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != ListenRequest) return;
        var list = data?.GetStringArrayListExtra(RecognizerIntent.ExtraResults);
        if (resultCode != Result.Ok || list == null || list.Count == 0)
        {
            _state.Text = "Não ouvi nada";
            _reply.Text = "Toque em Falar para tentar de novo.";
            ScheduleClose(6000);
            return;
        }
        _ = RunAsync(list[0]!);
    }

    async Task RunAsync(string text)
    {
        _busy = true;
        _again.Enabled = false;
        _state.Text = "Você disse";
        _heard.Text = "“" + text.Trim() + "”";
        _reply.Text = "Falando com o PC…";
        _reply.SetTextColor(Sub);
        VoiceCommands.Result r;
        try { r = await Task.Run(() => VoiceCommands.RunAsync(text, ConfirmAsync)); }
        catch (Exception e) { r = new VoiceCommands.Result("Não deu certo: " + e.Message, false); }
        _busy = false;
        _again.Enabled = true;
        Show(r.Reply, r.Ok);
        if (r.Route != null && r.Ok) OpenInApp(r.Route);
        else ScheduleClose(r.Ok ? 4500 : 9000);
    }

    void Show(string reply, bool ok)
    {
        _reply.Text = reply;
        _reply.SetTextColor(ok ? Good : Bad);
        Speak(reply);
    }

    /// <summary>Confirmação com toque (fechar programa, desligar): nunca só pela voz.</summary>
    Task<bool> ConfirmAsync(string title, string message, string ok)
    {
        var tcs = new TaskCompletionSource<bool>();
        RunOnUiThread(() =>
        {
            Speak(title);
            new AlertDialog.Builder(this, Android.Resource.Style.ThemeDeviceDefaultDialogAlert)
                .SetTitle(title)!
                .SetMessage(message)!
                .SetPositiveButton(ok, (_, _) => tcs.TrySetResult(true))!
                .SetNegativeButton("Cancelar", (_, _) => tcs.TrySetResult(false))!
                .SetOnCancelListener(new CancelListener(() => tcs.TrySetResult(false)))!
                .Show();
        });
        return tcs.Task;
    }

    sealed class CancelListener(Action a) : Java.Lang.Object, IDialogInterfaceOnCancelListener
    {
        public void OnCancel(IDialogInterface? dialog) => a();
    }

    void OpenInApp(string route)
    {
        // Abre a tela no app (modo jogo, processos...) depois de dar tempo de ler/ouvir a resposta
        _handler.PostDelayed(() =>
        {
            var i = new Intent(Intent.ActionView, Android.Net.Uri.Parse("cventoinhas://abrir?rota=" + Uri.EscapeDataString(route)));
            i.SetPackage(PackageName);
            i.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
            try { StartActivity(i); } catch { }
            Finish();
        }, 1600);
    }

    void ScheduleClose(int ms) => _handler.PostDelayed(() => { if (!_busy && !_touched && !IsFinishing) Finish(); }, ms);

    void Speak(string text)
    {
        if (_tts == null) return;
        if (!_ttsReady) { _pendingSpeech = text; return; }
        _tts.Speak(text, QueueMode.Flush, null, "cv");
    }

    public void OnInit([GeneratedEnum] OperationResult status)
    {
        if (status != OperationResult.Success || _tts == null) return;
        _tts.SetLanguage(new Java.Util.Locale("pt", "BR"));
        _ttsReady = true;
        if (_pendingSpeech != null) { Speak(_pendingSpeech); _pendingSpeech = null; }
    }

    protected override void OnDestroy()
    {
        _handler.RemoveCallbacksAndMessages(null);
        // A fala termina mesmo com a janela fechando; só desliga o motor
        var tts = _tts;
        _tts = null;
        if (tts != null) new Handler(Looper.MainLooper!).PostDelayed(() => { try { tts.Shutdown(); } catch { } }, 6000);
        base.OnDestroy();
    }
}
