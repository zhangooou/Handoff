using System;
using System.Diagnostics;

namespace LanHandoff
{
    internal sealed class LinkQuality
    {
        private double _mean, _variation;
        private long _last;
        private int _samples,_gaps;
        private readonly System.Collections.Generic.Queue<double> _history=new System.Collections.Generic.Queue<double>();
        public double[] Samples(){lock(this) return _history.ToArray();}
        public string Detail {get {lock(this) return "Разброс "+_variation.ToString("0.0")+" мс   ·   Паузы замеров "+_gaps;}}

        public void Record(long start, long now)
        {
            if (start <= 0 || start > now) return;
            double ms = 1000.0 * (now - start) / Stopwatch.Frequency;
            if (ms > SessionChannel.TimeoutMs) return;
            lock (this)
            {
                if (_samples == 0) _mean = ms;
                else
                {
                    _variation += (Math.Abs(ms - _mean) - _variation) / 4;
                    _mean += (ms - _mean) / 4;
                }
                if(_last!=0 && now-_last>2*Stopwatch.Frequency) _gaps++;
                if(_history.Count==60) _history.Dequeue();
                _history.Enqueue(ms);
                _last = now;
                _samples++;
            }
        }

        public string Describe(long now)
        {
            lock (this)
            {
                if (_samples == 0) return "Измерение…";
                if (now - _last > Stopwatch.Frequency * 3L) return "Нет ответа";
                string grade = _mean < 15 && _variation < 5 ? "Отличная" :
                    _mean < 50 && _variation < 15 ? "Хорошая" : "Нестабильная";
                return (_mean < 1 ? "<1" : Math.Round(_mean).ToString("0")) + " мс  ·  " + grade;
            }
        }
    }
}
