using UnityEngine;

namespace FunctionGraphs
{
    /// <summary>Example: moves this object up/down by sampling a FunctionGraph over its domain, looping forever.</summary>
    public class FunctionGraphExample : MonoBehaviour
    {
        public FunctionGraph graph = new FunctionGraph();
        public float speed = 1f;
        public float heightScale = 1f;

        Vector3 startPosition;

        void Awake()
        {
            startPosition = transform.position;
        }

        void Update()
        {
            float length = graph.DomainMax - graph.DomainMin;
            float x = length > 0f
                ? graph.DomainMin + Mathf.Repeat(Time.time * speed, length)
                : graph.DomainMin;

            transform.position = startPosition + Vector3.up * (graph.Evaluate(x) * heightScale);
        }
    }
}
