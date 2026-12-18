using Sts2.SeedFinder.Core.Cards;

namespace Sts2.SeedFinder.Core;

/// <summary>Positive-term probability calculations for minimum card copy counts.</summary>
internal static class CopyOdds
{
    public static double Uniform(int pool, int[] counts, int draws, CardMatchMode mode)
    {
        if (counts.Length == 0 || pool == 0) return 0;
        if (mode == CardMatchMode.All && counts.Sum() > draws) return 0;
        double[,] choose = new double[draws+1,draws+1];
        for (int n=0;n<=draws;n++)
        {
            choose[n,0]=choose[n,n]=1;
            for(int j=1;j<n;j++) choose[n,j]=choose[n-1,j-1]+choose[n-1,j];
        }
        var powers=new double[draws+1]; powers[0]=1;
        for(int j=1;j<=draws;j++) powers[j]=powers[j-1]/pool;
        double[] Include(double[] old, int minimum, int maximum)
        {
            var next=new double[draws+1];
            for(int n=0;n<=draws;n++)
            for(int j=minimum;j<=Math.Min(n,maximum);j++)
                next[n]+=choose[n,j]*powers[j]*old[n-j];
            return next;
        }
        double[] Other(int categories) => Enumerable.Range(0,draws+1)
            .Select(n=>Math.Pow((pool-categories)/(double)pool,n)).ToArray();
        if(mode==CardMatchMode.All)
        {
            var dp=Other(counts.Length);
            foreach(int count in counts) dp=Include(dp,count,draws);
            return Math.Clamp(dp[draws],0,1);
        }
        // Disjoint events: this is the FIRST selected type whose requested count is met.
        // Summing these directly avoids losing tiny probabilities in 1 - P(no matches).
        double probability=0;
        for(int first=0;first<counts.Length;first++)
        {
            var dp=Other(first+1);
            for(int prior=0;prior<first;prior++) dp=Include(dp,0,counts[prior]-1);
            probability+=Include(dp,counts[first],draws)[draws];
        }
        return Math.Clamp(probability,0,1);
    }

    public static (double Low,double High) Draft(int[] sizes, int[] rarities, int[] counts,
        int ascension, CardMatchMode mode)
    {
        double rare=ascension>=CardRewardGenerator.Scarcity ? .0149f : .03f;
        double[] weights=[1-rare-.37f,.37f,rare];
        for(int r=0;r<3;r++) if(sizes[r]==0 && weights[r]>0)
            for(int step=1;step<=3;step++)
            { int to=(r+step)%3; if(sizes[to]==0)continue; weights[to]+=weights[r];weights[r]=0;break; }
        double Avoid(int[] missing)
        {
            int[] taken=[0,0,0];
            double Walk(int draw)
            {
                if(draw==3)return 1;
                double result=0;
                for(int r=0;r<3;r++)
                {
                    int left=sizes[r]-taken[r]; if(left<=0)continue;
                    double p=weights[r]*(left-missing[r])/left; if(p<=0)continue;
                    taken[r]++;result+=p*Walk(draw+1);taken[r]--;
                }
                return Math.Clamp(result,0,1);
            }
            return Walk(0);
        }
        var offered=rarities.Select(r=> {int[] missing=[0,0,0];missing[r]=1;return 1-Avoid(missing);}).ToArray();
        var marginal=counts.Select((n,i)=>SearchPlanning.Chance(10,offered[i],n)).ToArray();
        if(counts.Length==1)return (marginal[0],marginal[0]);
        if(mode==CardMatchMode.Any)return (marginal.Max(),Math.Min(1,marginal.Sum()));
        if(counts.Sum()>10)return (0,0);

        var strides=new int[counts.Length];int stride=1,initial=0;
        for(int i=0;i<counts.Length;i++) {strides[i]=stride;initial+=counts[i]*stride;stride*=counts[i]+1;}
        var priority=Enumerable.Range(0,counts.Length).OrderByDescending(i=>rarities[i]).ToArray();
        var transitions=new Dictionary<int,(int Next,double Probability)[]>();
        var states=new Dictionary<int,double>{{initial,1}};
        for(int round=0;round<10;round++)
        {
            var next=new Dictionary<int,double>();
            foreach(var (state,value) in states)
            {
                if(!transitions.TryGetValue(state,out var choices))
                {
                    var list=new List<(int,double)>();int[] prefix=[0,0,0];double before=1;
                    foreach(int i in priority)
                    {
                        if(state/strides[i]%(counts[i]+1)==0)continue;
                        prefix[rarities[i]]++;double after=Avoid(prefix);
                        list.Add((state-strides[i],Math.Max(0,before-after)));before=after;
                    }
                    list.Add((state,before));transitions[state]=choices=list.ToArray();
                }
                foreach(var (destination,p) in choices) if(p>0)
                    next[destination]=next.GetValueOrDefault(destination)+value*p;
            }
            states=next;
        }
        double lower=states.GetValueOrDefault(0),upper=1;int remaining=10;
        for(int i=0;i<counts.Length;i++)
        {
            // Assign unordered sets of rounds to identical copies; do not overcount c! ways.
            for(int j=1;j<=counts[i];j++) upper*=(remaining-j+1d)/j;
            remaining-=counts[i];upper*=Math.Pow(offered[i],counts[i]);
        }
        upper=Math.Min(upper,marginal.Min());
        return (lower,Math.Clamp(Math.Max(lower,upper),0,1));
    }
}
