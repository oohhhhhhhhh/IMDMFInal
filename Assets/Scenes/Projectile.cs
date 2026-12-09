using UnityEngine;

public sealed class Projectile : MonoBehaviour
{
    private bool _spent;

    private void OnTriggerEnter(Collider otherCollider)
    {
        HandleHit(otherCollider);
    }

    private void OnCollisionEnter(Collision collision)
    {
        HandleHit(collision.collider);
    }

    private void HandleHit(Collider otherCollider)
    {
        if (_spent)
        {
            return;
        }

        var enemyShip = otherCollider.GetComponentInParent<EnemyShip>();
        if (enemyShip != null)
        {
            _spent = true;
            enemyShip.HitByPlayer();
            Destroy(gameObject);
            return;
        }

        var fracture = otherCollider.GetComponentInParent<Fracture>();
        if (fracture != null && fracture.fractured != null)
        {
            _spent = true;
            fracture.FractureObject();
            Destroy(gameObject);
        }
    }
}
