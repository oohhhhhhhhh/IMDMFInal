using UnityEngine;

public sealed class Asteroid : MonoBehaviour
{
    private Transform _playerShip;
    private ShipController _shipController;
    private Rigidbody _body;
    private float _despawnDistanceSquared;

    internal void Initialize(Transform playerShip, ShipController shipController, float despawnDistance)
    {
        _playerShip = playerShip;
        _shipController = shipController;
        _body = GetComponent<Rigidbody>();
        _despawnDistanceSquared = despawnDistance * despawnDistance;
    }

    private void FixedUpdate()
    {
        if (_playerShip == null || _body == null
            || (_body.position - _playerShip.position).sqrMagnitude > _despawnDistanceSquared)
        {
            Destroy(gameObject);
        }
    }

    private void OnDestroy()
    {
        if (_shipController != null)
        {
            _shipController.UnregisterAsteroid(this);
        }
    }

    private void OnTriggerEnter(Collider otherCollider)
    {
        HandleShipImpact(otherCollider);
    }

    private void OnCollisionEnter(Collision collision)
    {
        HandleShipImpact(collision.collider);
    }

    private void HandleShipImpact(Collider otherCollider)
    {
        if (_shipController == null || _playerShip == null
            || (otherCollider.transform != _playerShip
                && !otherCollider.transform.IsChildOf(_playerShip)))
        {
            return;
        }

        _shipController.DestroyPlayerShip();
    }
}
