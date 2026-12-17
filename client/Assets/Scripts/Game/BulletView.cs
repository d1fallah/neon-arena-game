// A bullet is not a network entity: a `shot` event carries its origin and angle and every client moves it
// in a straight line at the rules' speed. The server decides hits; this object is only decoration.
using UnityEngine;

namespace NeonArena.Game
{
    public class BulletView : MonoBehaviour
    {
        Vector3 velocity;
        float life;

        public void Init(Vector3 pos, float angRad, float speedUnity, float lifeSeconds, float lagCompensationSeconds)
        {
            velocity = new Vector3(Mathf.Cos(angRad), Mathf.Sin(angRad), 0) * speedUnity;
            life = lifeSeconds;
            transform.position = pos + velocity * Mathf.Max(0, lagCompensationSeconds);
            transform.rotation = Quaternion.Euler(0, 0, angRad * Mathf.Rad2Deg);
        }

        void Update()
        {
            transform.position += velocity * Time.deltaTime;
            life -= Time.deltaTime;
            if (life <= 0) Destroy(gameObject);
        }
    }
}
