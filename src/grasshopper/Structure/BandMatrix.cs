using System;

namespace Breakpoint.Structure
{
    /// <summary>
    /// Symmetric positive-definite band matrix with in-place Cholesky (L L^T) solve.
    /// Grillage stiffness matrices only couple neighbouring nodes, so storing the
    /// band makes a 7 000-unknown slab solve in a fraction of a second.
    /// </summary>
    public class BandMatrix
    {
        private readonly int _n, _bw, _w;
        private readonly double[] _a;          // _a[i * _w + (i - j)] holds entry (i, j), j <= i
        private double[] _diagonal;
        private bool _factored;

        public BandMatrix(int size, int halfBandwidth)
        {
            _n = size;
            _bw = halfBandwidth;
            _w = halfBandwidth + 1;
            _a = new double[size * _w];
        }

        public int Size
        {
            get { return _n; }
        }

        public void Add(int i, int j, double value)
        {
            if (j > i)
            {
                int t = i;
                i = j;
                j = t;
            }
            if (i - j > _bw)
                throw new InvalidOperationException("Entry outside the band");
            _a[i * _w + (i - j)] += value;
        }

        public double Get(int i, int j)
        {
            if (j > i)
            {
                int t = i;
                i = j;
                j = t;
            }
            return i - j > _bw ? 0.0 : _a[i * _w + (i - j)];
        }

        /// <summary>Cholesky factorisation. Returns -1, or the first row that is not supported (a mechanism).</summary>
        public int Factor()
        {
            _diagonal = new double[_n];
            for (int i = 0; i < _n; i++)
                _diagonal[i] = _a[i * _w];

            for (int i = 0; i < _n; i++)
            {
                int j0 = Math.Max(0, i - _bw);
                for (int j = j0; j <= i; j++)
                {
                    double sum = _a[i * _w + (i - j)];
                    for (int k = j0; k < j; k++)
                        sum -= _a[i * _w + (i - k)] * _a[j * _w + (j - k)];
                    if (i == j)
                    {
                        if (sum <= 1e-9 * Math.Max(_diagonal[i], 1e-30))
                            return i;
                        _a[i * _w] = Math.Sqrt(sum);
                    }
                    else
                    {
                        _a[i * _w + (i - j)] = sum / _a[j * _w];
                    }
                }
            }
            _factored = true;
            return -1;
        }

        public double[] Solve(double[] b)
        {
            if (!_factored)
                throw new InvalidOperationException("Call Factor first");
            double[] y = new double[_n];
            for (int i = 0; i < _n; i++)
            {
                double sum = b[i];
                for (int k = Math.Max(0, i - _bw); k < i; k++)
                    sum -= _a[i * _w + (i - k)] * y[k];
                y[i] = sum / _a[i * _w];
            }
            double[] x = new double[_n];
            for (int i = _n - 1; i >= 0; i--)
            {
                double sum = y[i];
                int kMax = Math.Min(_n - 1, i + _bw);
                for (int k = i + 1; k <= kMax; k++)
                    sum -= _a[k * _w + (k - i)] * x[k];
                x[i] = sum / _a[i * _w];
            }
            return x;
        }
    }
}
