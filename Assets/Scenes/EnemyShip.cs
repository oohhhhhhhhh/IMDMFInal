using UnityEngine;

public sealed class EnemyShip : MonoBehaviour
{
    private const float SeparationDistanceSquared = 1600f;
    private const float CohesionStrength = 0.025f;
    private const float SeparationStrength = 14f;
    private const float WanderStrength = 4f;
    private const float WanderTurnSpeed = 0.8f;

    private ShipController _shipController;
    private Rigidbody _body;
    private Vector3 _velocity;
    private Vector3 _wanderDirection;
    private Vector3 _wanderTargetDirection;
    private float _nextWanderChangeTime;

    internal Vector3 Velocity => _velocity;

    internal void Initialize(ShipController shipController, Vector3 initialVelocity)
    {
        _shipController = shipController;
        _body = GetComponent<Rigidbody>();
        _velocity = initialVelocity;
        _wanderDirection = initialVelocity.sqrMagnitude > 0f
            ? initialVelocity.normalized
            : Random.onUnitSphere;
        _wanderTargetDirection = Random.onUnitSphere;
        _nextWanderChangeTime = Time.time + Random.Range(1.5f, 3.5f);
    }

    private void FixedUpdate()
    {
        if (_shipController == null || _body == null)
        {
            return;
        }

        var enemyShips = _shipController.EnemyShips;
        var center = Vector3.zero;
        var averageVelocity = Vector3.zero;
        var separation = Vector3.zero;

        foreach (var enemyShip in enemyShips)
        {
            center += enemyShip.transform.position;
            averageVelocity += enemyShip.Velocity;

            if (enemyShip == this)
            {
                continue;
            }

            var offset = _body.position - enemyShip.transform.position;
            var distanceSquared = offset.sqrMagnitude;
            if (distanceSquared > 0f && distanceSquared < SeparationDistanceSquared)
            {
                separation += offset / distanceSquared;
            }
        }

        if (enemyShips.Count > 0)
        {
            center /= enemyShips.Count;
            averageVelocity /= enemyShips.Count;
        }

        if (Time.time >= _nextWanderChangeTime)
        {
            _wanderTargetDirection = Random.onUnitSphere;
            _nextWanderChangeTime = Time.time + Random.Range(1.5f, 3.5f);
        }

        _wanderDirection = Vector3.Slerp(
            _wanderDirection,
            _wanderTargetDirection,
            WanderTurnSpeed * Time.fixedDeltaTime);

        var steering = (center - _body.position) * CohesionStrength
            + (averageVelocity - _velocity) * 0.5f
            + separation * SeparationStrength
            + _wanderDirection * WanderStrength;
        _velocity += Vector3.ClampMagnitude(steering, 12f) * Time.fixedDeltaTime;
        _velocity = Vector3.ClampMagnitude(_velocity, 9f);

        _body.MovePosition(_body.position + _velocity * Time.fixedDeltaTime);
        if (_velocity.sqrMagnitude > 0.01f)
        {
            var targetRotation = Quaternion.LookRotation(_velocity, Vector3.up);
            _body.MoveRotation(Quaternion.Slerp(
                _body.rotation,
                targetRotation,
                2f * Time.fixedDeltaTime));
        }
    }

    internal void HitByPlayer()
    {
        if (_shipController != null)
        {
            _shipController.DestroyEnemy(this);
        }
    }
}
