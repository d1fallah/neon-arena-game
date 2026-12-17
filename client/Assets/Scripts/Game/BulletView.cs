// A bullet is not a network entity: a `shot` event carries its origin and angle and every client moves it
// in a straight line at the rules' speed. The server decides hits; this object is only decoration.
using UnityEngine;

namespace NeonArena.Game
{
    public class BulletView : MonoBehaviour
    {
        Vector3 velocity;
        float life;
        System.Func<Vector3, bool> blocked;   // true when a point is inside an obstacle

        public void Init(Vector3 pos, float angRad, float speedUnity, float lifeSeconds, float lagCompensationSeconds, System.Func<Vector3, bool> blockedTest = null)
        {
            velocity = new Vector3(Mathf.Cos(angRad), Mathf.Sin(angRad), 0) * speedUnity;
            life = lifeSeconds;
            blocked = blockedTest;
            transform.position = pos + velocity * Mathf.Max(0, lagCompensationSeconds);
            transform.rotation = Quaternion.Euler(0, 0, angRad * Mathf.Rad2Deg);
        }

        void Update()
        {
            // step in small pieces so a fast bullet cannot skip over a thin wall
            Vector3 step = velocity * Time.deltaTime;
            int n = Mathf.Max(1, Mathf.CeilToInt(step.magnitude / 0.1f));
            for (int i = 0; i < n; i++)
            {
                transform.position += step / n;
                if (blocked != null && blocked(transform.position)) { Destroy(gameObject); return; }
            }
            life -= Time.deltaTime;
            if (life <= 0) Destroy(gameObject);
        }
    }
}

namespace NeonArena.Game
{
    /// <summary>Expands a LineRenderer circle and fades it out, then destroys itself.</summary>
    public class RingFx : MonoBehaviour
    {
        LineRenderer lr; Color color; float maxR, dur, t;

        public void Init(LineRenderer line, Color c, float maxRadius, float seconds)
        {
            lr = line; color = c; maxR = maxRadius; dur = Mathf.Max(0.05f, seconds);
            Apply();
        }

        void Update()
        {
            t += Time.deltaTime;
            if (t >= dur) { Destroy(gameObject); return; }
            Apply();
        }

        void Apply()
        {
            float k = Mathf.Clamp01(t / dur);
            float r = Mathf.Lerp(maxR * 0.15f, maxR, 1f - (1f - k) * (1f - k));
            var c = color; c.a = 1f - k;
            lr.startColor = lr.endColor = c;
            lr.startWidth = lr.endWidth = Mathf.Lerp(0.09f, 0.02f, k);
            int n = lr.positionCount;
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.PI * 2f / n;
                lr.SetPosition(i, new Vector3(Mathf.Cos(a) * r, Mathf.Sin(a) * r, 0));
            }
        }
    }
}
