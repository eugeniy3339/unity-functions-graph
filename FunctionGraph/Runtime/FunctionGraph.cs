using System;
using System.Collections.Generic;
using UnityEngine;

namespace FunctionGraphs
{
    /// <summary>How the typed expression and the drawn curve are merged into the final result.</summary>
    public enum CombineMode
    {
        /// <summary>result = expression(x) + drawn(x)   (drawn curve acts as an offset)</summary>
        Add,
        /// <summary>result = expression(x) * drawn(x)   (drawn curve acts as a scale)</summary>
        Multiply,
        /// <summary>result = drawn(x), the expression is ignored</summary>
        DrawnOnly,
        /// <summary>result = expression(x), the drawn curve is ignored</summary>
        ExpressionOnly,
    }

    public enum TangentMode
    {
        /// <summary>Smooth tangent computed from the neighbouring keys.</summary>
        Auto,
        /// <summary>Horizontal tangent.</summary>
        Flat,
        /// <summary>Straight line towards each neighbour.</summary>
        Linear,
        /// <summary>Tangents are taken from inTangent / outTangent.</summary>
        Free,
    }

    [Serializable]
    public struct GraphKey
    {
        public float x;
        public float y;
        public float inTangent;
        public float outTangent;
        public TangentMode tangentMode;

        public GraphKey(float x, float y, TangentMode tangentMode = TangentMode.Auto)
        {
            this.x = x;
            this.y = y;
            inTangent = 0f;
            outTangent = 0f;
            this.tangentMode = tangentMode;
        }
    }

    /// <summary>
    /// A function y = f(x) that is limited to a domain [DomainMin, DomainMax].
    /// f is built from a typed expression (see <see cref="FunctionExpression"/>) and/or a hand-drawn
    /// cubic Hermite curve (keys), merged according to <see cref="CombineMode"/>.
    /// With <see cref="LimitDomain"/> on (default), Evaluate returns the value at the nearest domain edge
    /// for x outside the domain. With it off, the domain is ignored and x is used as given.
    /// </summary>
    [Serializable]
    public class FunctionGraph
    {
        // Serialized field names, shared with the editor scripts so they cannot drift apart.
        public const string DomainMinField = nameof(domainMin);
        public const string DomainMaxField = nameof(domainMax);
        public const string LimitDomainField = nameof(limitDomain);
        public const string ModeField = nameof(combineMode);
        public const string ExpressionField = nameof(expression);
        public const string KeysField = nameof(keys);

        [SerializeField] bool limitDomain = true;
        [SerializeField] float domainMin = 0f;
        [SerializeField] float domainMax = 1f;
        [SerializeField] CombineMode combineMode = CombineMode.Add;
        [SerializeField] string expression = "";
        [SerializeField] List<GraphKey> keys = new List<GraphKey>
        {
            new GraphKey(0f, 0f),
            new GraphKey(1f, 0f),
        };

        // compiled-expression cache (not serialized)
        [NonSerialized] bool isCompiled;
        [NonSerialized] string compiledSource;
        [NonSerialized] FunctionExpression compiled;
        [NonSerialized] string compileError;

        public FunctionGraph() { }

        public FunctionGraph(float domainMin, float domainMax, CombineMode mode, string expression, IEnumerable<GraphKey> keys, bool limitDomain = true)
        {
            SetDomain(domainMin, domainMax);
            this.limitDomain = limitDomain;
            combineMode = mode;
            this.expression = expression ?? "";
            this.keys = keys != null ? new List<GraphKey>(keys) : new List<GraphKey>();
            this.keys.Sort((a, b) => a.x.CompareTo(b.x));
        }

        // ---------------------------------------------------------------- settings

        /// <summary>When false, DomainMin/DomainMax are ignored by Evaluate (the graph is defined for every x).</summary>
        public bool LimitDomain
        {
            get { return limitDomain; }
            set { limitDomain = value; }
        }

        public float DomainMin { get { return domainMin; } }
        public float DomainMax { get { return domainMax; } }

        public void SetDomain(float min, float max)
        {
            if (max < min) max = min;
            domainMin = min;
            domainMax = max;
        }

        public CombineMode Mode
        {
            get { return combineMode; }
            set { combineMode = value; }
        }

        public string Expression
        {
            get { return expression ?? ""; }
            set { expression = value ?? ""; }
        }

        /// <summary>True when Expression is non-empty and valid.</summary>
        public bool HasExpression
        {
            get { EnsureCompiled(); return compiled != null; }
        }

        /// <summary>Parse error of the expression, or null when it is empty or valid.</summary>
        public string ExpressionError
        {
            get { EnsureCompiled(); return compileError; }
        }

        // ---------------------------------------------------------------- evaluation

        /// <summary>Final value of the function at x. When LimitDomain is on, x is clamped to the domain first.</summary>
        public float Evaluate(float x)
        {
            if (limitDomain)
            {
                float lo = Mathf.Min(domainMin, domainMax);
                float hi = Mathf.Max(domainMin, domainMax);
                x = Mathf.Clamp(x, lo, hi);
            }

            switch (combineMode)
            {
                case CombineMode.DrawnOnly:
                    return EvaluateDrawn(x, 0f);
                case CombineMode.ExpressionOnly:
                    return EvaluateExpression(x, 0f);
                case CombineMode.Multiply:
                    return EvaluateExpression(x, 1f) * EvaluateDrawn(x, 1f);
                default:
                    return EvaluateExpression(x, 0f) + EvaluateDrawn(x, 0f);
            }
        }

        /// <summary>Typed part only (0 when there is no valid expression). Does not clamp x.</summary>
        public float EvaluateExpression(float x)
        {
            return EvaluateExpression(x, 0f);
        }

        /// <summary>Drawn part only (0 when there are no keys). Does not clamp x.</summary>
        public float EvaluateDrawn(float x)
        {
            return EvaluateDrawn(x, 0f);
        }

        float EvaluateExpression(float x, float whenMissing)
        {
            EnsureCompiled();
            return compiled != null ? compiled.Evaluate(x) : whenMissing;
        }

        float EvaluateDrawn(float x, float whenMissing)
        {
            int n = keys.Count;
            if (n == 0) return whenMissing;
            if (n == 1) return keys[0].y;
            if (x <= keys[0].x) return keys[0].y;
            if (x >= keys[n - 1].x) return keys[n - 1].y;

            int lo = 0;
            int hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (keys[mid].x <= x) lo = mid; else hi = mid;
            }

            GraphKey a = keys[lo];
            GraphKey b = keys[lo + 1];
            float dx = b.x - a.x;
            if (dx <= 1e-8f) return b.y;

            float inA, outA, inB, outB;
            GetTangents(lo, out inA, out outA);
            GetTangents(lo + 1, out inB, out outB);

            float t = (x - a.x) / dx;
            float t2 = t * t;
            float t3 = t2 * t;
            float h00 = 2f * t3 - 3f * t2 + 1f;
            float h10 = t3 - 2f * t2 + t;
            float h01 = -2f * t3 + 3f * t2;
            float h11 = t3 - t2;
            return h00 * a.y + h10 * dx * outA + h01 * b.y + h11 * dx * inB;
        }

        // ---------------------------------------------------------------- keys

        public int KeyCount { get { return keys.Count; } }

        public GraphKey GetKey(int index)
        {
            return keys[index];
        }

        /// <summary>Adds a key keeping keys sorted by x. An existing key at the same x is overwritten. Returns its index.</summary>
        public int AddKey(float x, float y, TangentMode mode = TangentMode.Auto)
        {
            int index = 0;
            for (int i = 0; i < keys.Count; i++)
            {
                if (Mathf.Abs(keys[i].x - x) < 1e-6f)
                {
                    keys[i] = new GraphKey(x, y, mode);
                    return i;
                }
                if (keys[i].x < x) index = i + 1;
            }
            keys.Insert(index, new GraphKey(x, y, mode));
            return index;
        }

        public void RemoveKeyAt(int index)
        {
            keys.RemoveAt(index);
        }

        public void ClearKeys()
        {
            keys.Clear();
        }

        /// <summary>The tangents (slopes) actually used for a key, after resolving its TangentMode.</summary>
        public void GetTangents(int index, out float inTangent, out float outTangent)
        {
            GraphKey k = keys[index];
            if (k.tangentMode == TangentMode.Free)
            {
                inTangent = k.inTangent;
                outTangent = k.outTangent;
                return;
            }
            if (k.tangentMode == TangentMode.Flat)
            {
                inTangent = 0f;
                outTangent = 0f;
                return;
            }

            int n = keys.Count;
            bool hasPrev = index > 0;
            bool hasNext = index < n - 1;
            float before = hasPrev ? Slope(index - 1, index) : (hasNext ? Slope(index, index + 1) : 0f);
            float after = hasNext ? Slope(index, index + 1) : before;

            if (k.tangentMode == TangentMode.Linear)
            {
                inTangent = before;
                outTangent = after;
                return;
            }

            // Auto
            float s;
            if (hasPrev && hasNext)
            {
                float dx = keys[index + 1].x - keys[index - 1].x;
                s = dx > 1e-8f ? (keys[index + 1].y - keys[index - 1].y) / dx : 0f;
            }
            else
            {
                s = after;
            }
            inTangent = s;
            outTangent = s;
        }

        float Slope(int a, int b)
        {
            float dx = keys[b].x - keys[a].x;
            return dx > 1e-8f ? (keys[b].y - keys[a].y) / dx : 0f;
        }

        // ---------------------------------------------------------------- internals

        void EnsureCompiled()
        {
            string source = expression ?? "";
            if (isCompiled && string.Equals(source, compiledSource)) return;

            isCompiled = true;
            compiledSource = source;
            compiled = null;
            compileError = null;

            if (string.IsNullOrWhiteSpace(source)) return;

            if (!FunctionExpression.TryCompile(source, out compiled, out compileError))
                compiled = null;
        }
    }
}
