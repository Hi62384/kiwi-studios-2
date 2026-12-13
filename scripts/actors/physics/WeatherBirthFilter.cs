using Godot;
using System;
using System.Collections.Generic;

// Samples actual candidate birth positions, not the actor pivot. The
// maximum authored rate is the candidate flux. Local precipitation and
// shelter thin that flux deterministically by stable source candidate ID.
internal sealed class WeatherBirthFilter
{
    internal const int MaximumQueries=64;
    private readonly Func<Vector3,double> _sample;
    private readonly Dictionary<Vector3,double> _coverage=new();
    internal int Queries=>_coverage.Count;
    internal bool Exhausted {get;private set;}
    internal WeatherBirthFilter(Func<Vector3,double> sample)=>_sample=sample;
    internal bool Accept(Vector3 position,long id)
    {
        if(!position.IsFinite()||id<0)return false;
        if(!_coverage.TryGetValue(position,out double amount))
        {
            // Exact repeated positions are inexpensive. Never invent
            // precipitation for an unmeasured location beyond the budget.
            if(_coverage.Count>=MaximumQueries){Exhausted=true;return false;}
            amount=_sample(position);
            amount=double.IsFinite(amount)?Math.Clamp(amount,0,1):0;
            _coverage.Add(position,amount);
        }
        if(amount<=0)return false;
        if(amount>=1)return true;
        // A low-discrepancy sequence keeps fractional intensity stable
        // without a wall-clock RNG or extra persistent state.
        ulong bits=unchecked((ulong)id*11400714819323198485UL+7046029254386353131UL);
        return (bits>>11)*(1.0/9007199254740992.0)<amount;
    }
}
