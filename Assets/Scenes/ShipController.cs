using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Unity.XR.CoreUtils;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Gravity;
using UnityEngine.XR.Interaction.Toolkit.UI;
using UnityEngine.XR;

public sealed class ShipController : MonoBehaviour
{
    private const int EnemyShipCount = 5;
    private const float InitialEnemySpread = 36f;
    private const float ReplacementEnemySpread = 28f;
    private const float InactivityReminderDelay = 10f;
    private const float InactivityDeathDelay = 20f;
    private const int EnemyShipGoalIncrement = 10;
    private const float CameraSpawnAlignmentDuration = 0.5f;
    private const float RespawnCameraHeightOffset = 0.5f;
    private static bool _startImmediatelyAfterReload;
    private static bool _hasInitialSpawnCameraPosition;
    private static Vector3 _initialSpawnCameraPositionInShip;

    [SerializeField] private GameObject enemyShipPrefab;
    [SerializeField] private GameObject asteroidPrefab;
    [SerializeField] private AudioClip blasterSfx;
    [SerializeField] private AudioClip enemyExplosionSfx;
    [SerializeField] private AudioClip backgroundSoundtrack;
    [SerializeField] private float forwardSpeed = 8f;
    [SerializeField] private float boostMultiplier = 2f;
    [SerializeField] private float yawSpeed = 50f;
    [SerializeField] private float pitchSpeed = 50f;
    [SerializeField] private float rollSpeed = 75f;
    [SerializeField] private float fireInterval = 0.2f;
    [SerializeField] private float projectileSpeed = 60f;
    [SerializeField] private float projectileLifetime = 5f;
    [SerializeField] private float asteroidSpawnInterval = 5.5f;
    [SerializeField] private float asteroidSpawnDistance = 75f;
    [SerializeField] private float asteroidTargetSpread = 18f;
    [SerializeField] private float asteroidDespawnDistance = 110f;
    [SerializeField] private float asteroidMinimumSpeed = 12f;
    [SerializeField] private float asteroidMaximumSpeed = 22f;
    [SerializeField] private float cockpitCameraHeight = 0.85f;
    [SerializeField] private float cockpitCameraBackOffset = 1.6f;
    [SerializeField] private float skyboxRotationSpeed = 1f;

    private readonly InputAction _leftStick = new InputAction(
        "Left Stick", InputActionType.Value, expectedControlType: "Vector2");
    private readonly InputAction _rightStick = new InputAction(
        "Right Stick", InputActionType.Value, expectedControlType: "Vector2");
    private readonly InputAction _boost = new InputAction(
        "Boost", InputActionType.Button);
    private readonly InputAction _fire = new InputAction(
        "Fire", InputActionType.Button);
    private readonly List<EnemyShip> _enemyShips = new List<EnemyShip>();
    private readonly List<Asteroid> _asteroids = new List<Asteroid>();
    private Transform _ship;
    private Transform _xrOrigin;
    private XROrigin _xrOriginComponent;
    private Camera _playerCamera;
    private Transform[] _blasters;
    private AudioSource _soundEffectsSource;
    private AudioSource _musicSource;
    private Font _uiFont;
    private float _nextFireTime;
    private float _nextAsteroidSpawnTime;
    private float _lastEnemyDestroyedTime;
    private bool _playerShipDestroyed;
    private bool _gameStarted;
    private float _cameraSpawnAlignmentEndTime;
    private bool _inactivityReminderSpoken;
    private GameObject _startScreen;
    private GameObject _deathScreen;
    private GameObject _progressHud;
    private Text _progressText;
    private Text _asteroidIndicatorText;
    private Text _inactiveCountdownText;
    private int _shipsDestroyed;
    private int _shipDestroyGoal = EnemyShipGoalIncrement;
    private DeepVoiceAnnouncer _voiceAnnouncer;
    private Material _originalSkybox;
    private Material _rotatingSkybox;
    private float _skyboxRotation;

    internal IReadOnlyList<EnemyShip> EnemyShips => _enemyShips;

    private void Awake()
    {
        _leftStick.AddBinding("<XRController>{LeftHand}/{Primary2DAxis}");
        _rightStick.AddBinding("<XRController>{RightHand}/{Primary2DAxis}");
        _boost.AddBinding("<XRController>{LeftHand}/{GripButton}");
        _boost.AddBinding("<XRController>{RightHand}/{GripButton}");
        _fire.AddBinding("<XRController>{LeftHand}/{TriggerButton}");
        _fire.AddBinding("<XRController>{RightHand}/{TriggerButton}");
    }

    private void OnEnable()
    {
        _leftStick.Enable();
        _rightStick.Enable();
        _boost.Enable();
        _fire.Enable();
    }

    private void Start()
    {
        var startImmediately = _startImmediatelyAfterReload;
        _startImmediatelyAfterReload = false;
        _uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        SetupRotatingSkybox();

        var shipObject = GameObject.Find("Example1_Grey");
        var xrOrigin = GameObject.Find("XR Origin (XR Rig)");
        if (shipObject == null || xrOrigin == null)
        {
            Debug.LogError("Ship flight setup requires Example1_Grey and XR Origin (XR Rig) in BasicScene.", this);
            enabled = false;
            return;
        }

        if (enemyShipPrefab == null)
        {
            Debug.LogError("Enemy ship setup requires the Example2_Grey prefab.", this);
            enabled = false;
            return;
        }

        if (asteroidPrefab == null || asteroidPrefab.GetComponent<Fracture>() == null
            || asteroidPrefab.GetComponent<Fracture>().fractured == null)
        {
            Debug.LogError("Asteroid setup requires a prefab with a configured Fracture component.", this);
            enabled = false;
            return;
        }

        _ship = shipObject.transform;
        if (!AddPlayerShipCollisionCollider())
        {
            enabled = false;
            return;
        }

        var blasters = new List<Transform>();
        foreach (var child in shipObject.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == "Blaster")
            {
                blasters.Add(child);
            }
        }

        _blasters = blasters.ToArray();
        if (_blasters.Length == 0)
        {
            Debug.LogError("No Blaster modules were found on Example1_Grey.", this);
            enabled = false;
            return;
        }

        var seat = FindSeat(shipObject.transform);
        var cameraOffset = xrOrigin.transform.Find("Camera Offset");
        var xrOriginComponent = xrOrigin.GetComponent<XROrigin>();
        var playerCamera = xrOrigin.GetComponentInChildren<Camera>();
        if (seat == null || cameraOffset == null || xrOriginComponent == null || playerCamera == null)
        {
            Debug.LogError("Could not find the ship cockpit seat, XR camera offset, or player camera.", this);
            enabled = false;
            return;
        }

        var isVrActive = XRSettings.isDeviceActive;
        if (isVrActive)
        {
            xrOriginComponent.CameraYOffset = cockpitCameraHeight;
        }

        var cameraOffsetHeight = isVrActive
            ? cameraOffset.localPosition.y
            : cockpitCameraHeight;
        cameraOffset.localPosition = new Vector3(
            cameraOffset.localPosition.x, cameraOffsetHeight - 0.15f, -cockpitCameraBackOffset);
        DisableOriginLocomotion(xrOrigin);

        xrOrigin.transform.SetParent(_ship, false);
        _xrOrigin = xrOrigin.transform;
        _xrOriginComponent = xrOriginComponent;
        _playerCamera = playerCamera;
        ResetCameraReference();

        SetupAudio();
        _voiceAnnouncer = gameObject.AddComponent<DeepVoiceAnnouncer>();
        SetupProgressHud();
        if (startImmediately)
        {
            StartGame();
        }
        else
        {
            if (_progressHud != null)
            {
                _progressHud.SetActive(false);
            }

            ShowStartScreen();
        }
    }

    private void Update()
    {
        if (_playerShipDestroyed)
        {
            return;
        }

        if (!_gameStarted)
        {
            if (_fire.WasPressedThisFrame())
            {
                StartGame();
            }

            return;
        }

        if (_ship == null)
        {
            return;
        }

        var timeSinceLastEnemyDestroyed = Time.time - _lastEnemyDestroyedTime;
        UpdateInactiveCountdown(timeSinceLastEnemyDestroyed);
        if (timeSinceLastEnemyDestroyed >= InactivityDeathDelay)
        {
            DestroyPlayerShip();
            return;
        }

        if (!_inactivityReminderSpoken
            && timeSinceLastEnemyDestroyed >= InactivityReminderDelay)
        {
            _voiceAnnouncer.Speak("Complete your task or be terminated.");
            _inactivityReminderSpoken = true;
        }

        if (_rotatingSkybox != null)
        {
            _skyboxRotation = Mathf.Repeat(
                _skyboxRotation + skyboxRotationSpeed * Time.deltaTime, 360f);
            _rotatingSkybox.SetFloat("_Rotation", _skyboxRotation);
        }

        var left = _leftStick.ReadValue<Vector2>();
        var right = _rightStick.ReadValue<Vector2>();
        var deltaTime = Time.deltaTime;

        _ship.Rotate(
            -right.y * pitchSpeed * deltaTime,
            left.x * yawSpeed * deltaTime,
            -right.x * rollSpeed * deltaTime,
            Space.Self);
        var speedMultiplier = _boost.IsPressed() ? boostMultiplier : 1f;
        var forwardInput = Mathf.Max(0f, left.y);
        _ship.position += _ship.forward * (forwardInput * forwardSpeed * speedMultiplier * deltaTime);

        if (Time.time >= _nextAsteroidSpawnTime)
        {
            SpawnAsteroid();
            _nextAsteroidSpawnTime = Time.time + asteroidSpawnInterval;
        }

        UpdateAsteroidIndicator();

        if (_fire.IsPressed() && Time.time >= _nextFireTime)
        {
            FireBlasters();
            _nextFireTime = Time.time + fireInterval;
        }
    }

    private void LateUpdate()
    {
        if ((_hasInitialSpawnCameraPosition && Time.unscaledTime > _cameraSpawnAlignmentEndTime)
            || _ship == null || _xrOrigin == null || _xrOriginComponent == null || _playerCamera == null)
        {
            return;
        }

        if (_hasInitialSpawnCameraPosition)
        {
            var respawnCameraPosition = _initialSpawnCameraPositionInShip;
            respawnCameraPosition.y += RespawnCameraHeightOffset;
            var targetCameraPosition = _ship.TransformPoint(respawnCameraPosition);
            if (!_xrOriginComponent.MoveCameraToWorldLocation(targetCameraPosition))
            {
                Debug.LogError("Could not restore the initial XR camera position.", this);
                _cameraSpawnAlignmentEndTime = Time.unscaledTime;
            }

            return;
        }

        var cameraHeightInShip = _ship.InverseTransformPoint(_playerCamera.transform.position).y;
        var targetCameraHeight = cockpitCameraHeight - 0.20f;
        _xrOrigin.localPosition += Vector3.up * (targetCameraHeight - cameraHeightInShip);
        if (Time.unscaledTime >= _cameraSpawnAlignmentEndTime)
        {
            _initialSpawnCameraPositionInShip =
                _ship.InverseTransformPoint(_playerCamera.transform.position);
            _hasInitialSpawnCameraPosition = true;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetInitialSpawnCameraPosition()
    {
        _hasInitialSpawnCameraPosition = false;
        _initialSpawnCameraPositionInShip = Vector3.zero;
    }

    private void OnDisable()
    {
        _leftStick.Disable();
        _rightStick.Disable();
        _boost.Disable();
        _fire.Disable();
    }

    private void OnDestroy()
    {
        _leftStick.Dispose();
        _rightStick.Dispose();
        _boost.Dispose();
        _fire.Dispose();

        if (_rotatingSkybox != null)
        {
            if (RenderSettings.skybox == _rotatingSkybox)
            {
                RenderSettings.skybox = _originalSkybox;
            }

            Destroy(_rotatingSkybox);
        }
    }

    private static void DisableOriginLocomotion(GameObject xrOrigin)
    {
        foreach (var provider in xrOrigin.GetComponentsInChildren<LocomotionProvider>(true))
        {
            if (provider is GravityProvider gravityProvider)
            {
                gravityProvider.useGravity = false;
            }
            else
            {
                provider.enabled = false;
            }
        }
    }

    private void SetupRotatingSkybox()
    {
        _originalSkybox = RenderSettings.skybox;
        if (_originalSkybox == null || !_originalSkybox.HasProperty("_Rotation"))
        {
            Debug.LogError("The active skybox material does not support rotation.", this);
            return;
        }

        _skyboxRotation = _originalSkybox.GetFloat("_Rotation");
        _rotatingSkybox = new Material(_originalSkybox)
        {
            name = _originalSkybox.name + " (Runtime)"
        };
        RenderSettings.skybox = _rotatingSkybox;
    }

    private void SetupAudio()
    {
        _soundEffectsSource = gameObject.AddComponent<AudioSource>();
        _soundEffectsSource.playOnAwake = false;
        _soundEffectsSource.spatialBlend = 0f;

        _musicSource = gameObject.AddComponent<AudioSource>();
        _musicSource.playOnAwake = false;
        _musicSource.spatialBlend = 0f;
        _musicSource.loop = true;
        _musicSource.volume = 0.7f;

        if (backgroundSoundtrack == null)
        {
            Debug.LogError("Background soundtrack is not assigned.", this);
        }
        else
        {
            _musicSource.clip = backgroundSoundtrack;
            _musicSource.Play();
        }

        if (blasterSfx == null)
        {
            Debug.LogError("Blaster sound effect is not assigned.", this);
        }

        if (enemyExplosionSfx == null)
        {
            Debug.LogError("Enemy explosion sound effect is not assigned.", this);
        }
    }

    private void FireBlasters()
    {
        if (blasterSfx != null)
        {
            _soundEffectsSource.PlayOneShot(blasterSfx, 0.55f);
        }

        foreach (var blaster in _blasters)
        {
            var direction = blaster.forward;
            var projectile = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            projectile.name = "Blaster Projectile";
            projectile.transform.SetPositionAndRotation(
                blaster.position + direction * 2.1f,
                Quaternion.LookRotation(direction));
            projectile.transform.localScale = Vector3.one * 0.12f;

            var renderer = projectile.GetComponent<Renderer>();
            renderer.material.color = new Color(1f, 0.25f, 0.05f);

            var body = projectile.AddComponent<Rigidbody>();
            body.useGravity = false;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            body.linearVelocity = direction * projectileSpeed;
            projectile.AddComponent<Projectile>();
            Destroy(projectile, projectileLifetime);
        }
    }

    private void SpawnAsteroid()
    {
        var spawnDirection = (
            _ship.forward
            + _ship.right * Random.Range(-0.75f, 0.75f)
            + _ship.up * Random.Range(-0.75f, 0.75f)).normalized;
        var spawnPosition = _ship.position + spawnDirection * asteroidSpawnDistance;
        var targetPosition = _ship.position + Random.insideUnitSphere * asteroidTargetSpread;
        var velocityDirection = (targetPosition - spawnPosition).normalized;
        var velocity = velocityDirection * Random.Range(asteroidMinimumSpeed, asteroidMaximumSpeed);
        var asteroidObject = Instantiate(asteroidPrefab, spawnPosition, Random.rotation);
        asteroidObject.name = "Asteroid";

        var body = asteroidObject.GetComponent<Rigidbody>();
        if (body == null)
        {
            body = asteroidObject.AddComponent<Rigidbody>();
        }

        body.useGravity = false;
        body.isKinematic = false;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.linearVelocity = velocity;
        body.angularVelocity = Random.insideUnitSphere * 0.4f;

        var asteroid = asteroidObject.AddComponent<Asteroid>();
        asteroid.Initialize(_ship, this, asteroidDespawnDistance);
        _asteroids.Add(asteroid);
    }

    private bool AddPlayerShipCollisionCollider()
    {
        if (_ship.GetComponentInChildren<Collider>(true) != null)
        {
            return true;
        }

        var renderers = _ship.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0)
        {
            Debug.LogError("Cannot create a collision volume because the player ship has no renderers.", this);
            return false;
        }

        var shipBounds = renderers[0].bounds;
        for (var i = 1; i < renderers.Length; i++)
        {
            shipBounds.Encapsulate(renderers[i].bounds);
        }

        var shipCollider = _ship.gameObject.AddComponent<BoxCollider>();
        shipCollider.isTrigger = true;
        shipCollider.center = _ship.InverseTransformPoint(shipBounds.center);
        shipCollider.size = shipBounds.size;
        return true;
    }

    internal void DestroyPlayerShip()
    {
        if (_ship == null || _playerShipDestroyed)
        {
            return;
        }

        _playerShipDestroyed = true;
        _gameStarted = false;
        if (_progressHud != null)
        {
            _progressHud.SetActive(false);
        }

        if (_voiceAnnouncer != null)
        {
            _voiceAnnouncer.Speak("Useless.");
        }

        if (_xrOrigin != null)
        {
            _xrOrigin.SetParent(null, true);
        }

        foreach (var enemyShip in _enemyShips)
        {
            enemyShip.enabled = false;
            Destroy(enemyShip.gameObject);
        }

        _enemyShips.Clear();
        var shipObject = _ship.gameObject;
        _ship = null;
        Destroy(shipObject);
        ShowDeathScreen();
    }

    private void StartGame()
    {
        if (_gameStarted || _ship == null)
        {
            return;
        }

        _gameStarted = true;
        if (_startScreen != null)
        {
            Destroy(_startScreen);
            _startScreen = null;
        }

        if (_progressHud != null)
        {
            _progressHud.SetActive(true);
        }

        SpawnInitialEnemyShips();
        _nextAsteroidSpawnTime = Time.time + asteroidSpawnInterval;
        _lastEnemyDestroyedTime = Time.time;
        UpdateInactiveCountdown(0f);
        _voiceAnnouncer.Speak("Destroy 10 aberrations.");
    }

    private void ShowStartScreen()
    {
        if (_playerCamera == null)
        {
            Debug.LogError("Cannot show the start screen because no camera is available.", this);
            return;
        }

        var canvasObject = CreateScreenCanvas("Start Screen", _playerCamera);
        _startScreen = canvasObject;
        var panelRect = CreateScreenPanel(canvasObject.transform);

        CreateUiText(panelRect, "SERVE YOUR PURPOSE", new Vector2(0f, 130f), 48);
        CreateUiText(panelRect, "Destroy", new Vector2(0f, 35f), 30);
        CreateUiButton(panelRect, "Start", Vector2.zero, StartGame);
    }

    private void ResetCameraReference()
    {
        if (_ship == null || _xrOrigin == null || _playerCamera == null)
        {
            Debug.LogError("Cannot reset the camera reference without the ship and XR camera.", this);
            return;
        }

        var playerYaw = _playerCamera.transform.eulerAngles.y;
        var cameraYawWithinOrigin =
            (Quaternion.Inverse(_xrOrigin.rotation) * _playerCamera.transform.rotation).eulerAngles.y;
        var headingAdjustment = Mathf.DeltaAngle(_ship.eulerAngles.y, playerYaw);
        _ship.rotation = Quaternion.AngleAxis(headingAdjustment, Vector3.up) * _ship.rotation;
        _xrOrigin.localPosition = new Vector3(0f, 0.03f, 1.9f);
        _xrOrigin.localRotation = Quaternion.Euler(0f, -cameraYawWithinOrigin, 0f);
        _cameraSpawnAlignmentEndTime = Time.unscaledTime + CameraSpawnAlignmentDuration;
    }

    private void ShowDeathScreen()
    {
        if (_playerCamera == null)
        {
            Debug.LogError("Cannot show the retry menu because no camera is available.", this);
            return;
        }

        var canvasObject = CreateScreenCanvas("Death Screen", _playerCamera);
        _deathScreen = canvasObject;
        var panelRect = CreateScreenPanel(canvasObject.transform);

        CreateUiText(panelRect, "SHIP DESTROYED", new Vector2(0f, 100f), 54);
        CreateUiText(
            panelRect,
            "Choose Retry to relaunch or Start Screen to return",
            new Vector2(0f, 5f),
            27);
        CreateUiButton(panelRect, "Retry", new Vector2(-155f, -115f), RetryCurrentScene);
        CreateUiButton(panelRect, "Start Screen", new Vector2(155f, -115f), ReturnToStartScreen);
    }

    private static GameObject CreateScreenCanvas(string name, Camera camera)
    {
        var canvasObject = new GameObject(
            name,
            typeof(RectTransform),
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(GraphicRaycaster),
            typeof(TrackedDeviceGraphicRaycaster));
        var canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = camera;
        canvas.sortingOrder = 100;

        var canvasRect = canvasObject.GetComponent<RectTransform>();
        canvasRect.SetParent(camera.transform, false);
        canvasRect.sizeDelta = new Vector2(900f, 600f);
        canvasRect.localPosition = new Vector3(0f, 0f, 2f);
        canvasRect.localRotation = Quaternion.identity;
        canvasRect.localScale = Vector3.one * 0.001f;
        return canvasObject;
    }

    private static RectTransform CreateScreenPanel(Transform canvas)
    {
        var panelObject = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        var panelRect = panelObject.GetComponent<RectTransform>();
        panelRect.SetParent(canvas, false);
        panelRect.anchorMin = Vector2.zero;
        panelRect.anchorMax = Vector2.one;
        panelRect.offsetMin = Vector2.zero;
        panelRect.offsetMax = Vector2.zero;
        panelObject.GetComponent<Image>().color = new Color(0.015f, 0.025f, 0.06f, 0.92f);
        return panelRect;
    }

    private void CreateUiButton(
        Transform parent,
        string label,
        Vector2 position,
        System.Action onClick)
    {
        var buttonObject = new GameObject(
            label + " Button",
            typeof(RectTransform),
            typeof(Image),
            typeof(Button));
        var buttonRect = buttonObject.GetComponent<RectTransform>();
        buttonRect.SetParent(parent, false);
        buttonRect.anchorMin = new Vector2(0.5f, 0.5f);
        buttonRect.anchorMax = new Vector2(0.5f, 0.5f);
        buttonRect.sizeDelta = new Vector2(300f, 90f);
        buttonRect.anchoredPosition = position;

        var buttonImage = buttonObject.GetComponent<Image>();
        buttonImage.color = new Color(0.12f, 0.38f, 0.72f, 1f);
        var button = buttonObject.GetComponent<Button>();
        button.targetGraphic = buttonImage;
        button.onClick.AddListener(() => onClick());
        CreateUiText(buttonRect, label, Vector2.zero, 34);
    }

    private void SetupProgressHud()
    {
        var camera = _xrOrigin != null ? _xrOrigin.GetComponentInChildren<Camera>() : Camera.main;
        if (camera == null)
        {
            Debug.LogError("Cannot show the ship destruction counter because no camera is available.", this);
            return;
        }

        _progressHud = new GameObject(
            "Ship Destruction Counter",
            typeof(RectTransform),
            typeof(Canvas));
        var canvas = _progressHud.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = camera;
        canvas.sortingOrder = 10;

        var canvasRect = _progressHud.GetComponent<RectTransform>();
        canvasRect.SetParent(camera.transform, false);
        canvasRect.sizeDelta = new Vector2(900f, 600f);
        canvasRect.localPosition = new Vector3(0f, 0f, 0.8f);
        canvasRect.localRotation = Quaternion.identity;
        canvasRect.localScale = Vector3.one * 0.001f;

        var panelObject = new GameObject("Counter Panel", typeof(RectTransform), typeof(Image));
        var panelRect = panelObject.GetComponent<RectTransform>();
        panelRect.SetParent(canvasRect, false);
        panelRect.anchorMin = Vector2.zero;
        panelRect.anchorMax = Vector2.zero;
        panelRect.sizeDelta = new Vector2(520f, 84f);
        panelRect.anchoredPosition = new Vector2(280f, 58f);
        panelObject.GetComponent<Image>().color = new Color(0.015f, 0.025f, 0.06f, 0.72f);

        _progressText = CreateUiText(panelRect, string.Empty, Vector2.zero, 36);
        UpdateProgressText();

        var indicatorObject = new GameObject("Asteroid Indicator", typeof(RectTransform), typeof(Image));
        var indicatorRect = indicatorObject.GetComponent<RectTransform>();
        indicatorRect.SetParent(canvasRect, false);
        indicatorRect.anchorMin = Vector2.zero;
        indicatorRect.anchorMax = Vector2.zero;
        indicatorRect.sizeDelta = new Vector2(400f, 84f);
        indicatorRect.anchoredPosition = new Vector2(680f, 58f);
        indicatorObject.GetComponent<Image>().color = new Color(0.015f, 0.025f, 0.06f, 0.72f);
        _asteroidIndicatorText = CreateUiText(indicatorRect, "ASTEROIDS CLEAR", Vector2.zero, 28);

        var countdownObject = new GameObject("Inactive Countdown", typeof(RectTransform), typeof(Text));
        var countdownRect = countdownObject.GetComponent<RectTransform>();
        countdownRect.SetParent(canvasRect, false);
        countdownRect.anchorMin = Vector2.one;
        countdownRect.anchorMax = Vector2.one;
        countdownRect.sizeDelta = new Vector2(120f, 80f);
        countdownRect.anchoredPosition = new Vector2(-72f, -50f);
        _inactiveCountdownText = countdownObject.GetComponent<Text>();
        _inactiveCountdownText.font = _uiFont;
        _inactiveCountdownText.fontSize = 50;
        _inactiveCountdownText.alignment = TextAnchor.MiddleCenter;
        _inactiveCountdownText.color = Color.red;
        _inactiveCountdownText.raycastTarget = false;
        UpdateInactiveCountdown(0f);
    }

    private Text CreateUiText(Transform parent, string value, Vector2 position, int fontSize)
    {
        var textObject = new GameObject("Text", typeof(RectTransform), typeof(Text));
        var textRect = textObject.GetComponent<RectTransform>();
        textRect.SetParent(parent, false);
        textRect.anchorMin = new Vector2(0.1f, 0.5f);
        textRect.anchorMax = new Vector2(0.9f, 0.5f);
        textRect.sizeDelta = new Vector2(0f, 70f);
        textRect.anchoredPosition = position;

        var text = textObject.GetComponent<Text>();
        text.font = _uiFont;
        text.text = value;
        text.fontSize = fontSize;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.raycastTarget = false;
        return text;
    }

    private void UpdateProgressText()
    {
        if (_progressText != null)
        {
            _progressText.text = $"Ships destroyed: {_shipsDestroyed} / {_shipDestroyGoal}";
        }
    }

    private void UpdateInactiveCountdown(float timeSinceLastEnemyDestroyed)
    {
        if (_inactiveCountdownText != null)
        {
            var secondsRemaining = Mathf.Max(
                0,
                Mathf.CeilToInt(InactivityDeathDelay - timeSinceLastEnemyDestroyed));
            _inactiveCountdownText.text = secondsRemaining.ToString();
        }
    }

    private void UpdateAsteroidIndicator()
    {
        if (_asteroidIndicatorText == null || _playerCamera == null)
        {
            return;
        }

        Asteroid nearestAsteroid = null;
        var nearestDistanceSquared = float.MaxValue;
        for (var i = _asteroids.Count - 1; i >= 0; i--)
        {
            var asteroid = _asteroids[i];
            if (asteroid == null)
            {
                _asteroids.RemoveAt(i);
                continue;
            }

            var distanceSquared = (asteroid.transform.position - _playerCamera.transform.position).sqrMagnitude;
            if (distanceSquared < nearestDistanceSquared)
            {
                nearestAsteroid = asteroid;
                nearestDistanceSquared = distanceSquared;
            }
        }

        if (nearestAsteroid == null)
        {
            _asteroidIndicatorText.text = "ASTEROIDS CLEAR";
            _asteroidIndicatorText.color = Color.white;
            return;
        }

        var localPosition = _playerCamera.transform.InverseTransformPoint(nearestAsteroid.transform.position);
        var direction = localPosition.z < 0f
            ? "BEHIND"
            : Mathf.Abs(localPosition.x) >= Mathf.Abs(localPosition.y)
                ? (localPosition.x < 0f ? "LEFT" : "RIGHT")
                : (localPosition.y < 0f ? "BELOW" : "ABOVE");
        var distance = Mathf.Sqrt(nearestDistanceSquared);
        _asteroidIndicatorText.text = $"ASTEROID {direction} - {distance:F0} m";
        _asteroidIndicatorText.color = distance <= 20f
            ? new Color(1f, 0.25f, 0.15f)
            : new Color(1f, 0.8f, 0.25f);
    }

    internal void UnregisterAsteroid(Asteroid asteroid)
    {
        _asteroids.Remove(asteroid);
    }

    private void RetryCurrentScene()
    {
        LoadCurrentScene(true);
    }

    private void ReturnToStartScreen()
    {
        LoadCurrentScene(false);
    }

    private void LoadCurrentScene(bool startImmediately)
    {
        var activeScene = SceneManager.GetActiveScene();
        if (string.IsNullOrEmpty(activeScene.path))
        {
            Debug.LogError("Cannot reload because the active scene has no asset path.", this);
            return;
        }

        _startImmediatelyAfterReload = startImmediately;
        SceneManager.LoadScene(activeScene.path);
    }

    internal void DestroyEnemy(EnemyShip enemyShip)
    {
        if (_ship == null || _playerShipDestroyed)
        {
            _enemyShips.Remove(enemyShip);
            Destroy(enemyShip.gameObject);
            return;
        }

        if (!_enemyShips.Remove(enemyShip))
        {
            return;
        }

        if (enemyExplosionSfx != null)
        {
            _soundEffectsSource.PlayOneShot(enemyExplosionSfx);
        }

        _lastEnemyDestroyedTime = Time.time;
        _inactivityReminderSpoken = false;
        _shipsDestroyed++;
        var goalMilestoneReached = _shipsDestroyed >= _shipDestroyGoal;
        if (goalMilestoneReached)
        {
            _shipDestroyGoal += EnemyShipGoalIncrement;
        }

        UpdateProgressText();
        if (goalMilestoneReached)
        {
            _voiceAnnouncer.SpeakImmediately("More.");
        }

        var spawnPosition = GetEnemyCenter();
        var spawnVelocity = GetEnemyAverageVelocity();
        enemyShip.gameObject.SetActive(false);
        Destroy(enemyShip.gameObject);

        if (_enemyShips.Count == 0)
        {
            spawnPosition = _ship.position + _ship.forward * 35f;
            spawnVelocity = _ship.forward * 7f;
        }

        SpawnEnemyShip(
            spawnPosition + Random.insideUnitSphere * ReplacementEnemySpread,
            spawnVelocity);
    }

    private void SpawnInitialEnemyShips()
    {
        var center = _ship.position + _ship.forward * 35f;
        for (var i = 0; i < EnemyShipCount; i++)
        {
            SpawnEnemyShip(
                center + Random.insideUnitSphere * InitialEnemySpread,
                _ship.forward * 7f + Random.insideUnitSphere);
        }
    }

    private void SpawnEnemyShip(Vector3 position, Vector3 velocity)
    {
        var enemyShipObject = Instantiate(
            enemyShipPrefab,
            position,
            Quaternion.LookRotation(velocity.sqrMagnitude > 0f ? velocity : Vector3.forward));
        enemyShipObject.name = "Enemy Example2_Grey";

        var collider = enemyShipObject.GetComponent<SphereCollider>();
        if (collider == null)
        {
            collider = enemyShipObject.AddComponent<SphereCollider>();
        }

        collider.radius = 4.5f;
        collider.isTrigger = true;

        var body = enemyShipObject.GetComponent<Rigidbody>();
        if (body == null)
        {
            body = enemyShipObject.AddComponent<Rigidbody>();
        }

        body.useGravity = false;
        body.isKinematic = true;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        body.interpolation = RigidbodyInterpolation.Interpolate;

        var enemyShip = enemyShipObject.AddComponent<EnemyShip>();
        enemyShip.Initialize(this, velocity);
        _enemyShips.Add(enemyShip);
    }

    private Vector3 GetEnemyCenter()
    {
        if (_enemyShips.Count == 0)
        {
            return _ship.position + _ship.forward * 35f;
        }

        var center = Vector3.zero;
        foreach (var enemyShip in _enemyShips)
        {
            center += enemyShip.transform.position;
        }

        return center / _enemyShips.Count;
    }

    private Vector3 GetEnemyAverageVelocity()
    {
        var averageVelocity = Vector3.zero;
        foreach (var enemyShip in _enemyShips)
        {
            averageVelocity += enemyShip.Velocity;
        }

        return _enemyShips.Count > 0
            ? averageVelocity / _enemyShips.Count
            : _ship.forward * 7f;
    }

    private static Transform FindSeat(Transform ship)
    {
        foreach (var child in ship.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == "CockpitEquipments_Seat"
                && child.parent != null
                && child.parent.name == "Cockpit3_InteriorDetails"
                && child.childCount > 0)
            {
                return child;
            }
        }

        return null;
    }
}
