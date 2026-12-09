using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

public sealed class DeepVoiceAnnouncer : MonoBehaviour
{
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private string _powerShellPath;
    private readonly Queue<string> _windowsSpeechQueue = new Queue<string>();
    private AudioSource _windowsAudioSource;
    private AudioClip _windowsAudioClip;
    private System.Diagnostics.Process _windowsSpeechProcess;
    private Coroutine _windowsSpeechCoroutine;
    private string _windowsWavePath;
#elif UNITY_ANDROID && !UNITY_EDITOR
    private AndroidJavaObject _androidSpeech;
    private readonly Queue<string> _androidSpeechQueue = new Queue<string>();
    private bool _androidSpeechInitialized;
    private int _utteranceId;
#endif

    private void Awake()
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        InitializeWindowsSpeech();
#elif UNITY_ANDROID && !UNITY_EDITOR
        InitializeAndroidSpeech();
#else
        Debug.LogError("Deep voice announcements are supported on Windows and Android.", this);
#endif
    }

    public void Speak(string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase))
        {
            Debug.LogError("Cannot speak an empty announcement.", this);
            return;
        }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        SpeakWindows(phrase);
#elif UNITY_ANDROID && !UNITY_EDITOR
        SpeakAndroid(phrase, 1);
#endif
    }

    public void SpeakImmediately(string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase))
        {
            Debug.LogError("Cannot speak an empty announcement.", this);
            return;
        }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        SpeakWindowsImmediately(phrase);
#elif UNITY_ANDROID && !UNITY_EDITOR
        SpeakAndroidImmediately(phrase);
#endif
    }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private void InitializeWindowsSpeech()
    {
        var systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
        _powerShellPath = Path.Combine(
            systemDirectory,
            "WindowsPowerShell\\v1.0\\powershell.exe");
        if (!File.Exists(_powerShellPath))
        {
            _powerShellPath = null;
            Debug.LogError("Windows PowerShell is unavailable; Windows text-to-speech cannot start.", this);
            return;
        }

        _windowsAudioSource = GetComponent<AudioSource>();
        if (_windowsAudioSource == null)
        {
            _windowsAudioSource = gameObject.AddComponent<AudioSource>();
        }

        _windowsAudioSource.playOnAwake = false;
        _windowsAudioSource.spatialBlend = 0f;
        _windowsAudioSource.volume = 1f;
        _windowsAudioSource.pitch = 0.65f;
    }

    private void SpeakWindows(string phrase)
    {
        if (string.IsNullOrEmpty(_powerShellPath))
        {
            Debug.LogError("Windows text-to-speech is not initialized.", this);
            return;
        }

        _windowsSpeechQueue.Enqueue(phrase);
        if (_windowsSpeechCoroutine == null)
        {
            _windowsSpeechCoroutine = StartCoroutine(ProcessWindowsSpeechQueue());
        }
    }

    private void SpeakWindowsImmediately(string phrase)
    {
        if (string.IsNullOrEmpty(_powerShellPath))
        {
            Debug.LogError("Windows text-to-speech is not initialized.", this);
            return;
        }

        _windowsSpeechQueue.Clear();
        if (_windowsSpeechCoroutine != null)
        {
            StopCoroutine(_windowsSpeechCoroutine);
            _windowsSpeechCoroutine = null;
        }

        if (_windowsSpeechProcess != null)
        {
            try
            {
                if (!_windowsSpeechProcess.HasExited)
                {
                    _windowsSpeechProcess.Kill();
                    _windowsSpeechProcess.WaitForExit();
                }
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning("Could not stop the current Windows announcement: " + exception, this);
            }
            catch (System.ComponentModel.Win32Exception exception)
            {
                Debug.LogWarning("Could not stop the current Windows announcement: " + exception, this);
            }
            finally
            {
                _windowsSpeechProcess.Dispose();
                _windowsSpeechProcess = null;
            }
        }

        if (_windowsAudioSource != null)
        {
            _windowsAudioSource.Stop();
            _windowsAudioSource.clip = null;
        }

        if (_windowsAudioClip != null)
        {
            Destroy(_windowsAudioClip);
            _windowsAudioClip = null;
        }

        DeleteWindowsWaveFile();
        _windowsSpeechQueue.Enqueue(phrase);
        _windowsSpeechCoroutine = StartCoroutine(ProcessWindowsSpeechQueue());
    }

    private System.Collections.IEnumerator ProcessWindowsSpeechQueue()
    {
        while (_windowsSpeechQueue.Count > 0)
        {
            var phrase = _windowsSpeechQueue.Dequeue();
            _windowsWavePath = Path.Combine(
                Application.temporaryCachePath,
                "deep-voice-" + Guid.NewGuid().ToString("N") + ".wav");

            var process = StartWindowsSpeechProcess(phrase, _windowsWavePath);
            if (process == null)
            {
                DeleteWindowsWaveFile();
                continue;
            }

            _windowsSpeechProcess = process;
            var errorOutput = new StringBuilder();
            process.ErrorDataReceived += (sender, eventArgs) =>
            {
                if (!string.IsNullOrEmpty(eventArgs.Data))
                {
                    errorOutput.AppendLine(eventArgs.Data);
                }
            };
            process.BeginErrorReadLine();
            while (!process.HasExited)
            {
                yield return null;
            }

            var exitCode = process.ExitCode;
            process.WaitForExit();
            process.Dispose();
            _windowsSpeechProcess = null;
            if (exitCode != 0 || !File.Exists(_windowsWavePath))
            {
                Debug.LogError(
                    "Windows SAPI could not generate speech. Exit code: "
                    + exitCode + ". " + errorOutput,
                    this);
                DeleteWindowsWaveFile();
                continue;
            }

            using (var request = UnityWebRequestMultimedia.GetAudioClip(
                new Uri(_windowsWavePath).AbsoluteUri,
                AudioType.WAV))
            {
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogError("Could not load generated Windows speech: " + request.error, this);
                }
                else
                {
                    _windowsAudioClip = DownloadHandlerAudioClip.GetContent(request);
                    NormalizeWindowsAudioClip(_windowsAudioClip);
                }
            }

            DeleteWindowsWaveFile();
            if (_windowsAudioClip == null)
            {
                continue;
            }

            _windowsAudioSource.clip = _windowsAudioClip;
            _windowsAudioSource.Play();
            while (_windowsAudioSource.isPlaying)
            {
                yield return null;
            }

            _windowsAudioSource.Stop();
            _windowsAudioSource.clip = null;
            Destroy(_windowsAudioClip);
            _windowsAudioClip = null;
        }

        _windowsSpeechCoroutine = null;
    }

    private void NormalizeWindowsAudioClip(AudioClip clip)
    {
        if (clip == null)
        {
            Debug.LogError("Could not amplify a missing Windows speech clip.", this);
            return;
        }

        var samples = new float[clip.samples * clip.channels];
        if (!clip.GetData(samples, 0))
        {
            Debug.LogWarning("Could not amplify the generated Windows speech clip.", this);
            return;
        }

        var peak = 0f;
        var sumSquares = 0d;
        foreach (var sample in samples)
        {
            peak = Mathf.Max(peak, Mathf.Abs(sample));
            sumSquares += sample * sample;
        }

        if (peak < 0.001f || samples.Length == 0)
        {
            Debug.LogWarning("The generated Windows speech clip is silent.", this);
            return;
        }

        var rms = Mathf.Sqrt((float)(sumSquares / samples.Length));
        var gain = Mathf.Min(0.42f / rms, 4f);
        if (gain <= 1f)
        {
            return;
        }

        const float limiterThreshold = 0.75f;
        const float outputCeiling = 0.98f;
        var limiterRange = outputCeiling - limiterThreshold;
        for (var i = 0; i < samples.Length; i++)
        {
            var amplifiedSample = samples[i] * gain;
            var magnitude = Mathf.Abs(amplifiedSample);
            if (magnitude > limiterThreshold)
            {
                var excess = magnitude - limiterThreshold;
                magnitude = limiterThreshold + limiterRange * (1f - Mathf.Exp(-excess / limiterRange));
            }

            samples[i] = Mathf.Sign(amplifiedSample) * Mathf.Min(magnitude, outputCeiling);
        }

        if (!clip.SetData(samples, 0))
        {
            Debug.LogWarning("Could not apply the Windows speech volume adjustment.", this);
        }
    }

    private System.Diagnostics.Process StartWindowsSpeechProcess(string phrase, string wavePath)
    {
        try
        {
            var encodedPhrase = Convert.ToBase64String(Encoding.UTF8.GetBytes(phrase));
            var encodedPath = Convert.ToBase64String(Encoding.UTF8.GetBytes(wavePath));
            var script =
                "$ErrorActionPreference = 'Stop'; " +
                "$ProgressPreference = 'SilentlyContinue'; " +
                "$text = [System.Text.Encoding]::UTF8.GetString(" +
                "[System.Convert]::FromBase64String('" + encodedPhrase + "')); " +
                "$wavePath = [System.Text.Encoding]::UTF8.GetString(" +
                "[System.Convert]::FromBase64String('" + encodedPath + "')); " +
                "$speaker = New-Object -ComObject 'SAPI.SpVoice'; " +
                "$voices = $speaker.GetVoices('Gender=Male', ''); " +
                "if ($voices.Count -gt 0) { $speaker.Voice = $voices.Item(0); }; " +
                "$speaker.Rate = -1; " +
                "$safeText = [System.Security.SecurityElement]::Escape($text); " +
                "$ssml = '<pitch middle=\"-10\">' + $safeText + '</pitch>'; " +
                "$stream = New-Object -ComObject 'SAPI.SpFileStream'; " +
                "$stream.Open($wavePath, 3, $false); " +
                "$speaker.AudioOutputStream = $stream; " +
                "[void]$speaker.Speak($ssml, 8); " +
                "$stream.Close();";
            var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = _powerShellPath,
                Arguments = "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand "
                    + encodedScript,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                RedirectStandardError = true
            };

            var process = System.Diagnostics.Process.Start(startInfo);
            if (process == null)
            {
                Debug.LogError("Could not start Windows text-to-speech.", this);
            }

            return process;
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            Debug.LogError("Could not start Windows PowerShell for text-to-speech: " + exception, this);
        }
        catch (InvalidOperationException exception)
        {
            Debug.LogError("Could not start Windows text-to-speech: " + exception, this);
        }
        catch (System.Security.SecurityException exception)
        {
            Debug.LogError("Windows security settings blocked text-to-speech: " + exception, this);
        }

        return null;
    }

    private void DeleteWindowsWaveFile()
    {
        if (string.IsNullOrEmpty(_windowsWavePath))
        {
            return;
        }

        try
        {
            if (File.Exists(_windowsWavePath))
            {
                File.Delete(_windowsWavePath);
            }
        }
        catch (IOException exception)
        {
            Debug.LogWarning("Could not remove a temporary speech file: " + exception, this);
        }
        catch (UnauthorizedAccessException exception)
        {
            Debug.LogWarning("Could not remove a temporary speech file: " + exception, this);
        }

        _windowsWavePath = null;
    }
#elif UNITY_ANDROID && !UNITY_EDITOR
    private sealed class AndroidSpeechInitListener : AndroidJavaProxy
    {
        private readonly DeepVoiceAnnouncer _announcer;

        public AndroidSpeechInitListener(DeepVoiceAnnouncer announcer)
            : base("android.speech.tts.TextToSpeech$OnInitListener")
        {
            _announcer = announcer;
        }

        public void onInit(int status)
        {
            _announcer.OnAndroidSpeechInitialized(status);
        }
    }

    private void InitializeAndroidSpeech()
    {
        try
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
            {
                _androidSpeech = new AndroidJavaObject(
                    "android.speech.tts.TextToSpeech",
                    activity,
                    new AndroidSpeechInitListener(this));
            }
        }
        catch (AndroidJavaException exception)
        {
            Debug.LogError("Could not initialize Android text-to-speech: " + exception, this);
        }
    }

    private void OnAndroidSpeechInitialized(int status)
    {
        if (status != 0)
        {
            Debug.LogError("Android text-to-speech initialization failed with status " + status + ".", this);
            return;
        }

        try
        {
            using (var localeClass = new AndroidJavaClass("java.util.Locale"))
            using (var locale = localeClass.GetStatic<AndroidJavaObject>("US"))
            {
                var languageStatus = _androidSpeech.Call<int>("setLanguage", locale);
                if (languageStatus < 0)
                {
                    Debug.LogError("The Android text-to-speech engine does not support US English.", this);
                    return;
                }
            }

            SelectAndroidMaleVoice();
            _androidSpeech.Call<int>("setPitch", 0.55f);
            _androidSpeech.Call<int>("setSpeechRate", 0.9f);
            _androidSpeechInitialized = true;

            while (_androidSpeechQueue.Count > 0)
            {
                SpeakAndroid(_androidSpeechQueue.Dequeue(), 1);
            }
        }
        catch (AndroidJavaException exception)
        {
            Debug.LogError("Could not configure Android text-to-speech: " + exception, this);
        }
    }

    private void SelectAndroidMaleVoice()
    {
        using (var voices = _androidSpeech.Call<AndroidJavaObject>("getVoices"))
        using (var iterator = voices.Call<AndroidJavaObject>("iterator"))
        {
            while (iterator.Call<bool>("hasNext"))
            {
                using (var voice = iterator.Call<AndroidJavaObject>("next"))
                {
                    var voiceName = voice.Call<string>("getName");
                    if (voiceName.IndexOf("male", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    _androidSpeech.Call<int>("setVoice", voice);
                    return;
                }
            }
        }

        Debug.LogWarning("No male Android speech voice was found; using the default voice at a lower pitch.", this);
    }

    private void SpeakAndroidImmediately(string phrase)
    {
        if (_androidSpeech == null)
        {
            Debug.LogError("Android text-to-speech is not initialized.", this);
            return;
        }

        _androidSpeechQueue.Clear();
        if (!_androidSpeechInitialized)
        {
            _androidSpeechQueue.Enqueue(phrase);
            return;
        }

        SpeakAndroid(phrase, 0);
    }

    private void SpeakAndroid(string phrase, int queueMode)
    {
        if (_androidSpeech == null)
        {
            Debug.LogError("Android text-to-speech is not initialized.", this);
            return;
        }

        if (!_androidSpeechInitialized)
        {
            _androidSpeechQueue.Enqueue(phrase);
            return;
        }

        try
        {
            using (var parameters = new AndroidJavaObject("android.os.Bundle"))
            {
                parameters.Call("putFloat", "volume", 1f);
                var result = _androidSpeech.Call<int>(
                    "speak",
                    phrase,
                    queueMode,
                    parameters,
                    "game-announcement-" + ++_utteranceId);
                if (result < 0)
                {
                    Debug.LogError("The Android text-to-speech engine rejected an announcement.", this);
                }
            }
        }
        catch (AndroidJavaException exception)
        {
            Debug.LogError("Android text-to-speech could not speak the announcement: " + exception, this);
        }
    }
#endif

    private void OnDestroy()
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        if (_windowsSpeechProcess != null)
        {
            try
            {
                if (!_windowsSpeechProcess.HasExited)
                {
                    _windowsSpeechProcess.Kill();
                }
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning("Could not stop the temporary speech process: " + exception, this);
            }
            catch (System.ComponentModel.Win32Exception exception)
            {
                Debug.LogWarning("Could not stop the temporary speech process: " + exception, this);
            }
            finally
            {
                _windowsSpeechProcess.Dispose();
                _windowsSpeechProcess = null;
            }
        }

        if (_windowsAudioSource != null)
        {
            _windowsAudioSource.Stop();
        }

        if (_windowsAudioClip != null)
        {
            Destroy(_windowsAudioClip);
            _windowsAudioClip = null;
        }

        DeleteWindowsWaveFile();
#elif UNITY_ANDROID && !UNITY_EDITOR
        if (_androidSpeech != null)
        {
            try
            {
                _androidSpeech.Call("stop");
                _androidSpeech.Call("shutdown");
            }
            catch (AndroidJavaException exception)
            {
                Debug.LogWarning("Android text-to-speech did not shut down cleanly: " + exception, this);
            }
            finally
            {
                _androidSpeech.Dispose();
                _androidSpeech = null;
            }
        }
#endif
    }
}
