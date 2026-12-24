/*
MIT License

Copyright (c) 2026 Atlas Dungeon Random contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Atlas.Dungeons;

/// <summary>All rectangles use half-open tile intervals. Positions at tile centres end in .5.</summary>
public readonly record struct TileRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public int CenterX => X + Width / 2;
    public int CenterY => Y + Height / 2;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
}
public readonly record struct Chamber(int Id, TileRect Bounds, int Elevation);
public readonly record struct Passage(int From, int To, TileRect Bounds, bool Horizontal);
public sealed record FloorPlan(int Size, IReadOnlyList<Chamber> Rooms, IReadOnlyList<Passage> Links)
{
    public int Loops => Links.Count - Rooms.Count + 1;
    /// <summary>Use the union of cuts to paint floors. Bounds are only envelopes.</summary>
    public FloorCarving? Carving { get; init; }
}
public sealed record FloorRequest(int Seed, int Size = 96, int Rooms = 14, int Loops = 2, int CorridorWidth = 3);

/// <summary>A stable SplitMix64 stream. Use distinct stream IDs for geometry and dressing.</summary>
public struct LayoutRandom(int seed, uint stream)
{
    private ulong state = ((ulong)stream << 32) | (uint)seed;
    public uint Next()
    {
        unchecked
        {
            ulong z = state += 0x9e3779b97f4a7c15UL;
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
            z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
            return (uint)((z ^ (z >> 31)) >> 32);
        }
    }
    public int Below(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        return (int)((Next() * (ulong)count) >> 32);
    }
    public void Shuffle<T>(IList<T> items)
    {
        for (int i = items.Count - 1; i > 0; --i)
        {
            int j = Below(i+1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}

public enum FloorLayout { Auto, Axis, Warren, Cloister, Ruins, Mirror }
public enum RoomForm { Hall, Elbow, Transept, Cross, Court, Apse, Octagon, Gallery, Broken }

/// <summary>Non-overlapping floor rectangles in global tile coordinates.</summary>
public sealed record RoomCut(RoomForm Form, IReadOnlyList<TileRect> Parts)
{
    public bool Contains(int x,int y)
    {
        for(int i=0;i<Parts.Count;i++) if(Parts[i].Contains(x,y))return true;
        return false;
    }
}

/// <summary>The lower coordinate of a threshold on a tile edge, and its outward unit normal.</summary>
public readonly record struct Threshold(int X,int Y,int Dx,int Dy)
{
    public bool HorizontalTravel => Dx!=0;
    public (int X,int Y) Inside(int slot) =>
        (X-Math.Max(0,Dx)+(Dy!=0?slot:0),Y-Math.Max(0,Dy)+(Dx!=0?slot:0));
}

/// <summary>Legs overlap by a width-square at corners. Only the two endpoints are doorways.</summary>
public sealed record PassageCut(Threshold Start,Threshold End,IReadOnlyList<TileRect> Legs);

/// <summary>Rooms and passages are indexed in the same order as FloorPlan.Rooms and Links.</summary>
public sealed record FloorCarving(FloorLayout Layout, IReadOnlyList<RoomCut> Rooms, IReadOnlyList<PassageCut> Passages)
{
    public bool Compact {get;init;}
}

public sealed partial class FloorPlanner
{
    public const int MinimumRooms = 8, MaximumRooms = 20;
    public static int MaxLoops(int rooms)
    {
        int columns = (int)Math.Ceiling(Math.Sqrt(rooms));
        int rows = (rooms + columns - 1) / columns;
        return rooms - rows - columns + 1;
    }
}

/// <summary>Seeded, tile-based floor planning. No dependency on a host, map kit or physics engine.</summary>
public sealed partial class FloorPlanner
{
    private readonly FloorRequest request;
    private readonly FloorLayout layout;
    private readonly int size,count,width;
    private readonly int minLot;
    private LayoutRandom random;
    private readonly List<Site> sites=[];
    private readonly List<Edge> edges=[];
    private TileRect? voidArea;
    private bool transpose;
    private bool flip;
    private bool dense;
    private sealed record Site(TileRect Bounds,RoomCut Cut,int Height,int Band);
    private sealed record Edge(int A,int B,PassageCut Cut);

    public static FloorLayout Resolve(int seed) =>
        (FloorLayout)(1+new LayoutRandom(seed,0x464f524d).Below(5));

    public static FloorPlan Generate(FloorRequest request,FloorLayout layout=FloorLayout.Auto)=>
        Prepare(request,layout).Build();

    private static FloorPlanner Prepare(FloorRequest request,FloorLayout layout)
    {
        if(!Enum.IsDefined(layout))throw new ArgumentOutOfRangeException(nameof(layout));
        if(request.Rooms is < FloorPlanner.MinimumRooms or > FloorPlanner.MaximumRooms)
            throw new ArgumentOutOfRangeException(nameof(request.Rooms));
        if(request.Size is < 96 or > 256)throw new ArgumentOutOfRangeException(nameof(request.Size));
        if(request.CorridorWidth is <3 or >5)throw new ArgumentOutOfRangeException(nameof(request.CorridorWidth));
        if(request.Loops<0 || request.Loops>FloorPlanner.MaxLoops(request.Rooms))
            throw new ArgumentOutOfRangeException(nameof(request.Loops));
        return new FloorPlanner(request,layout==FloorLayout.Auto?Resolve(request.Seed):layout);
    }

    private FloorPlanner(FloorRequest request,FloorLayout layout)
    {
        this.request=request;
        this.layout=layout;
        (_,size,count,_,width)=request;
        minLot=layout==FloorLayout.Mirror && count==19?16:18;
    }

    private FloorPlan Build()
    {
        // Independent attempts keep rejected candidates out of subsequent decoration streams.
        for(uint attempt=0;attempt<36;attempt++)
        {
            sites.Clear();
            edges.Clear();
            voidArea=null;
            random=new LayoutRandom(request.Seed,0x56320000+attempt);
            dense=attempt>=8;
            transpose=random.Below(2)==0;
            flip=random.Below(2)==0;
            switch(layout)
            {
                case FloorLayout.Axis: Spine();break;
                case FloorLayout.Cloister:
                    if(attempt<4 && request.Loops<=2 && count<=16)Perimeter();
                    else Courtyard();
                    break;
                case FloorLayout.Mirror: Wings();break;
                case FloorLayout.Warren: Divide(new(0,0,size,size),count);break;
                case FloorLayout.Ruins: Fragments();break;
            }
            if(sites.Count==count && Connect())return Finish();
        }
        return Compact();
    }

    private int Between(int lo,int hi)=>lo+random.Below(hi-lo+1);
    private int Capacity(int w,int h)=>(w/minLot)*(h/minLot);

    // Each choice leaves enough area on both sides for their assigned room counts.
    private void Divide(TileRect area,int n,int band=0)
    {
        if(n==0)return;
        if(n==1){Add(area,band);return;}
        bool splitX=area.Width>area.Height;
        if(random.Below(4)==0)splitX=!splitX;
        for(int pass=0;pass<2;pass++,splitX=!splitX)
        {
            int length=splitX?area.Width:area.Height;
            int across=(splitX?area.Height:area.Width)/minLot;
            if(length<2*minLot || across==0)continue;
            int capacity=(length/minLot)*across;
            int left=Between(Math.Max(1,n-capacity+across),Math.Min(n-1,capacity-across));
            int a=(left+across-1)/across, b=(n-left+across-1)/across;
            if((a+b)*minLot>length)
            {
                // A split on a capacity boundary needs no partially filled extra row.
                left=(left/across)*across;
                a=left/across;
                b=(n-left+across-1)/across;
            }
            int cut=Math.Clamp(length*left/n+Between(-6,6),a*minLot,length-b*minLot);
            if(splitX)
            {
                Divide(area with {Width=cut},left,band);
                Divide(new(area.X+cut,area.Y,area.Width-cut,area.Height),n-left,band);
            }
            else
            {
                Divide(area with {Height=cut},left,band);
                Divide(new(area.X,area.Y+cut,area.Width,area.Height-cut),n-left,band);
            }
            return;
        }
        throw new InvalidOperationException("Partition cannot hold the assigned rooms.");
    }

    private void Spine()
    {
        int line=Between(Math.Max(count/5,3),Math.Min(5,count/2));
        int h=Between(22,Math.Min(size-2*minLot,Math.Max(24,size/3)));
        int n=count-line;
        int y=Between(minLot,size-h-minLot);
        int above=Capacity(size,y),below=Capacity(size,size-y-h);
        if(above+below<n)return;
        int k=Between(Math.Max(1,n-below),Math.Min(n-1,above));
        Strip(new(0,y,size,h),line,true,1);
        Divide(new(0,0,size,y),k,2);
        Divide(new(0,y+h,size,size-y-h),n-k,3);
    }

    private void Strip(TileRect area,int n,bool horizontal,int band)
    {
        for(int i=n;i>0;i--)
        {
            int length=horizontal?area.Width:area.Height;
            int take=i==1?length:Math.Clamp(length/i+Between(-5,5),minLot,length-(i-1)*minLot);
            if(horizontal)
            {
                Add(area with {Width=take},band);
                area=new(area.X+take,area.Y,length-take,area.Height);
            }
            else
            {
                Add(area with {Height=take},band);
                area=new(area.X,area.Y+take,area.Width,length-take);
            }
        }
    }

    private void Perimeter()
    {
        int north=Between(minLot,Math.Max(minLot,size/3));
        int south=Between(minLot,Math.Max(minLot,size/3));
        int east=Between(minLot,Math.Max(minLot,size/3));
        int west=Between(minLot,Math.Max(minLot,size/3));
        int middle=size-north-south;
        int[] capacities=[size/minLot,middle/minLot,size/minLot,middle/minLot];
        if(capacities.Sum()<count || middle<2*minLot)return;
        int[] lengths=[size,middle,size,middle];
        int[] portions=[2,1,2,1];
        for(int i=6;i<count;i++)
        {
            int band=Enumerable.Range(0,4).Where(k=>portions[k]<capacities[k])
                .MaxBy(k=>lengths[k]*10/(portions[k]+1)+random.Below(55));
            portions[band]++;
        }
        voidArea=new(west,north,size-east-west,middle);
        Strip(new(0,0,size,north),portions[0],true,1);
        Strip(new(size-east,north,east,middle),portions[1],false,2);
        int start=sites.Count;
        Strip(new(0,size-south,size,south),portions[2],true,3);
        sites.Reverse(start,sites.Count-start);
        start=sites.Count;
        Strip(new(0,north,west,middle),portions[3],false,4);
        sites.Reverse(start,sites.Count-start);
    }

    private void Wings()
    {
        int cap=count%2==0?0:Between(minLot,Math.Min(size/3,size-minLot*((count/2+(size/2/minLot)-1)/(size/2/minLot))));
        Divide(new(0,cap,size/2,size-cap),count/2);
        foreach(var s in sites.ToArray())
            sites.Add(new(Reflect(s.Bounds),new(s.Cut.Form,s.Cut.Parts.Select(Reflect).ToArray()),s.Height,s.Band));
        if(cap>0)
        {
            int w=Between(20,Math.Min(32,size/3));
            if((w+size)%2!=0)w--;
            var b=new TileRect((size-w)/2,4,w,cap-8);
            var form=random.Below(2)==0?RoomForm.Hall:RoomForm.Octagon;
            sites.Add(new(b,Shape(b,form,false,false),1,1));
        }
    }

    private void Courtyard()
    {
        // Larger cycle budgets need two ranks along one or more wings. Leave a
        // protected courtyard between four independently subdivided rectangles.
        int depth=Between(2*minLot,Math.Max(2*minLot,size/2-minLot/2));
        int south=Between(request.Loops>3 || count>16?2*minLot:minLot,size-depth-minLot);
        int h=size-depth-south;
        int west=Between(dense?size/3:minLot,Math.Max(minLot,(size-minLot)/2));
        int east=Between(dense?size/3:minLot,Math.Max(minLot,(size-minLot)/2));
        TileRect[] areas=[new(0,0,size,depth),new(size-east,depth,east,h),
            new(0,size-south,size,south),new(0,depth,west,h)];
        int[] number=[2,1,2,1];
        for(int i=6;i<count;i++)
        {
            int band=Enumerable.Range(0,4).Where(k=>number[k]<Capacity(areas[k].Width,areas[k].Height))
                .MaxBy(k=>areas[k].Width*areas[k].Height/(number[k]+1)+random.Below(180));
            number[band]++;
        }
        int inset=dense?6:0;
        voidArea=new(west+inset,depth+inset,size-west-east-2*inset,h-2*inset);
        for(int i=0;i<4;i++)Divide(areas[i],number[i],i+1);
    }

    private void Fragments()
    {
        int slack=Math.Min(Capacity(size,size)-count,Between(2,Math.Max(3,count/2)));
        Divide(new(0,0,size,size),count+slack);
        int cx=random.Below(2)*size,cy=random.Below(2)*size;
        while(sites.Count>count)
        {
            // Break away a variable number of neighbouring lots; leave a ragged shoreline.
            var removed=sites.MinBy(s=>Math.Abs(s.Bounds.CenterX-cx)+Math.Abs(s.Bounds.CenterY-cy)+random.Below(30))!;
            sites.Remove(removed);
            if(random.Below(3)==0){cx=size-cx;cy=size-cy;}
        }
    }

    private void Add(TileRect area,int band)
    {
        bool axis=layout==FloorLayout.Axis && band==1;
        int gap=width+(dense?5:3);
        int max=layout==FloorLayout.Ruins?23:axis?27:23;
        int Extent(int span)
        {
            int upper=Math.Min(max,Math.Max(9,span-gap));
            int lower=Math.Min(upper,axis?16:layout==FloorLayout.Warren?13:11);
            return Between(lower,upper);
        }
        int w=Extent(area.Width),h=Extent(area.Height);
        int Offset(int free)=>dense?free/2:Between(Math.Min(free/2,gap/2),free-Math.Min(free/2,gap/2));
        var b=new TileRect(area.X+Offset(area.Width-w),
            area.Y+(axis?(area.Height-h)/2:Offset(area.Height-h)),w,h);
        var form=PickForm(b,axis);
        if(dense && form is RoomForm.Broken or RoomForm.Cross or RoomForm.Transept or RoomForm.Gallery)
            form=random.Below(2)==0?RoomForm.Octagon:RoomForm.Hall;
        int elevation=axis?1:Between(-1,1);
        sites.Add(new(b,Shape(b,form,random.Below(2)==0,random.Below(2)==0),elevation,band));
    }
}

public sealed partial class FloorPlanner
{
    // Growth and partitioning share the same doorway router and loop budget.
    internal static FloorPlan BuildForModules(FloorRequest request,FloorLayout mode,out string distribution)
    {
        var planner=Prepare(request,mode);
        if(planner.layout!=FloorLayout.Mirror && new LayoutRandom(request.Seed,0x44495354).Below(4)!=0)
        {
            for(uint i=0;i<10;i++)
            {
                var plan=planner.Grow(i);
                if(plan!=null){distribution="Growth";return plan;}
            }
        }
        var split=planner.Build();
        distribution=split.Carving!.Compact?"Compact":"Partition";
        return split;
    }

    private FloorPlan? Grow(uint attempt)
    {
        sites.Clear();edges.Clear();voidArea=null;
        random=new LayoutRandom(request.Seed,0x47524f00+attempt);
        transpose=random.Below(2)==0;
        flip=random.Below(2)==0;
        dense=attempt>=6;
        int limit=Math.Min(size/18,6);
        int cols=Math.Min(limit,Math.Max(4,(int)Math.Ceiling(Math.Sqrt(count+6))));
        int rows=Math.Min(limit,(count+cols-1)/cols+Between(1,2));
        rows=Math.Max(rows,4);
        if(cols*rows<count)return null;
        int[] Cuts(int n)
        {
            var p=Enumerable.Range(0,n+1).Select(i=>i*18).ToArray();
            for(int i=0;i<size-18*n;i++)
                for(int k=1+random.Below(n);k<=n;k++)p[k]++;
            return p;
        }
        var xs=Cuts(cols);var ys=Cuts(rows);
        var possible=new List<(int X,int Y)>();
        for(int y=0;y<rows;y++)
        for(int x=0;x<cols;x++)possible.Add((x,y));
        var taken=new List<(int X,int Y)>();
        void Take((int X,int Y) p){if(possible.Remove(p))taken.Add(p);}
        int band=Between(1,rows-2);
        if(layout==FloorLayout.Axis)
        {
            for(int x=0;x<cols;x++)Take((x,band));
        }
        else if(layout==FloorLayout.Cloister)
        {
            int x=Between(1,cols-2),y=Between(1,rows-2);
            possible.Remove((x,y));
            voidArea=new(xs[x]+4,ys[y]+4,xs[x+1]-xs[x]-8,ys[y+1]-ys[y]-8);
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++)Take((x+dx,y+dy));
        }
        else
        {
            Take((Between(0,cols-1),band));
            if(layout==FloorLayout.Ruins)Take((cols-1-taken[0].X,rows-1-band));
        }
        // Grow toward branch tips for ruins, favor shared edges in dense warrens.
        // Reserved space deliberately remains empty, even when it can fit a lot.
        while(taken.Count<count)
        {
            int bestScore=int.MinValue;
            (int X,int Y) pick=default;
            foreach(var p in possible)
            {
                int touch=taken.Count(s=>Math.Abs(s.X-p.X)+Math.Abs(s.Y-p.Y)==1);
                if(touch==0)continue;
                int bias=layout switch
                {
                    FloorLayout.Warren=>touch*42,
                    FloorLayout.Ruins=>-touch*56,
                    FloorLayout.Axis=>touch*7+Math.Abs(p.Y-band)*24,
                    _=>touch*23
                };
                int score=bias+random.Below(97);
                if(score>bestScore){bestScore=score;pick=p;}
            }
            if(bestScore==int.MinValue)return null;
            Take(pick);
        }
        foreach(var (x,y) in taken)
        {
            int w=xs[x+1]-xs[x],h=ys[y+1]-ys[y];
            bool primary=layout==FloorLayout.Axis && y==band;
            int Side(int span)
            {
                int max=Math.Min(span-6,primary?24:20);
                return Between(Math.Min(primary?13:9,max),max);
            }
            int a=Side(w),b=Side(h);
            var area=new TileRect(xs[x]+Between(3,w-a-3),ys[y]+Between(3,h-b-3),a,b);
            var form=PickForm(area,primary);
            int zone=layout==FloorLayout.Cloister?y<band?0:y>band?2:x<cols/2?3:1:primary?1:2;
            sites.Add(new(area,Shape(area,form,random.Below(2)==1,random.Below(2)==1),
                primary?1:Between(-1,1),zone));
        }
        return Connect()?Finish():null;
    }
}

public sealed partial class FloorPlanner
{
    private RoomForm PickForm(TileRect b,bool axis)
    {
        int min=Math.Min(b.Width,b.Height);
        if(axis && min>=12)return random.Below(2)==0?RoomForm.Cross:RoomForm.Octagon;
        if(layout==FloorLayout.Ruins && random.Below(3)!=0)return RoomForm.Broken;
        if(layout==FloorLayout.Warren && random.Below(4)==0)return RoomForm.Elbow;
        if(layout==FloorLayout.Mirror && random.Below(4)==0)return RoomForm.Gallery;
        if(min>=13 && random.Below(4)==0)return RoomForm.Court;
        RoomForm[] forms=[RoomForm.Hall,RoomForm.Elbow,RoomForm.Transept,RoomForm.Cross,
            RoomForm.Apse,RoomForm.Octagon,RoomForm.Gallery,RoomForm.Broken];
        return forms[random.Below(forms.Length)];
    }

    // Build with exact integer cuts. Every outside wall retains a landing at least as wide
    // as a doorway, and the thinnest arm in a cut is at least four tiles across.
    private RoomCut Shape(TileRect b,RoomForm form,bool mirrorX,bool mirrorY)
    {
        int w=b.Width,h=b.Height,neck=width+1;
        int ax=Math.Max(1,Math.Min((w-neck)/2,w/3)),ay=Math.Max(1,Math.Min((h-neck)/2,h/3));
        int ex=Math.Min(w-neck,Between(w/3,(w+1)/2)),ey=Math.Min(h-neck,Between(h/3,(h+1)/2));
        int ring=Math.Clamp((Math.Min(w,h)-3)/2,4,5);
        int bevel=Math.Max(1,Math.Min(ax,ay));
        int dx=Between(1,ax),dy=Between(1,ay);
        bool Open(int x,int y)
        {
            if(mirrorX)x=w-1-x;
            if(mirrorY)y=h-1-y;
            int u=Math.Min(x,w-1-x),v=Math.Min(y,h-1-y);
            return form switch
            {
                RoomForm.Hall=>true,
                RoomForm.Elbow=>x>=ex || y>=ey,
                RoomForm.Transept=>u>=ax || y>=ey,
                RoomForm.Cross=>u>=ax || v>=ay,
                RoomForm.Court=>Math.Min(u,v)<ring,
                RoomForm.Apse=>y>=ay || u>=ax || (y>=ay/2 && u>=(ax+1)/2),
                RoomForm.Octagon=>u+v>=bevel,
                RoomForm.Gallery=>u<Math.Max(4,w/3) || v>=ay,
                RoomForm.Broken=>(x>=ax || y>=ey) && (w-1-x>=dx || h-1-y>=ay) &&
                    (x>=dx || h-1-y>=dy) && (w-1-x>=ax || y>=dy),
                _=>throw new InvalidOperationException()
            };
        }
        var parts=new List<TileRect>();
        for(int y=0;y<h;y++)
        for(int x=0;x<w;)
        {
            if(!Open(x,y)){x++;continue;}
            int left=x;
            while(x<w && Open(x,y))x++;
            var row=new TileRect(b.X+left,b.Y+y,x-left,1);
            int prev=parts.FindLastIndex(p=>p.Bottom==row.Y && p.X==row.X && p.Width==row.Width);
            if(prev<0)parts.Add(row);
            else parts[prev]=parts[prev] with {Height=parts[prev].Height+1};
        }
        return new(form,parts.AsReadOnly());
    }
}

public sealed partial class FloorPlanner
{
    private static bool Touch(TileRect a,TileRect b)=>a.X<=b.Right && b.X<=a.Right &&
        a.Y<=b.Bottom && b.Y<=a.Bottom;
    private static TileRect Swap(TileRect r)=>new(r.Y,r.X,r.Height,r.Width);
    private static Threshold Swap(Threshold d)=>new(d.Y,d.X,d.Dy,d.Dx);
    private TileRect Reflect(TileRect r)=>r with {X=size-r.Right};
    private Threshold Reflect(Threshold d)=>d with {X=size-d.X-(d.Dx==0?width:0),Dx=-d.Dx};
    private PassageCut Reflect(PassageCut p)=>new(Reflect(p.Start),Reflect(p.End),p.Legs.Select(Reflect).ToArray());

    private int[] Doors(Site site,int dx,int dy)
    {
        var b=site.Bounds;
        int begin=dx==0?b.X:b.Y, end=(dx==0?b.Right:b.Bottom)-width;
        bool OnWall(int t)=>dx==0?site.Cut.Contains(t,dy<0?b.Y:b.Bottom-1):
            site.Cut.Contains(dx<0?b.X:b.Right-1,t);
        var all=new List<int>();
        var inset=new List<int>();
        for(int i=begin;i<=end;i++)
        {
            bool fits=true;
            for(int k=0;k<width;k++)if(!OnWall(i+k)){fits=false;break;}
            if(!fits)continue;
            all.Add(i);
            if(OnWall(i-1) && OnWall(i+width))inset.Add(i);
        }
        var options=dense || inset.Count==0?all:inset;
        random.Shuffle(options);
        return options.ToArray();
    }

    private bool Clear(int a,int b,PassageCut p)
    {
        for(int j=0;j<p.Legs.Count;j++)
        {
            var r=p.Legs[j];
            if(r.X<1 || r.Y<1 || r.Right>=size || r.Bottom>=size)return false;
            if(voidArea.HasValue && Touch(r,voidArea.Value))return false;
            for(int i=0;i<sites.Count;i++)
            {
                if(i==a && j==0 || i==b && j==p.Legs.Count-1)continue;
                if(Touch(sites[i].Bounds,r))return false;
            }
            foreach(var e in edges)
                for(int k=0;k<e.Cut.Legs.Count;k++)if(Touch(e.Cut.Legs[k],r))return false;
        }
        return true;
    }

    // Try real door intervals on facing or perpendicular walls. Keep two straight landing
    // tiles before both bends, even for a lower chamber. A turn is never a new graph edge.
    private PassageCut? Route(int i,int j,bool straightOnly=false)
    {
        var a=sites[i];var b=sites[j];
        PassageCut? best=null;
        int cost=int.MaxValue;
        bool preferBend=!dense && !straightOnly && random.Below(5)<3;
        void Consider(Threshold start,Threshold end,TileRect[] legs,bool reverse,bool swap)
        {
            int length=0;
            foreach(var r in legs)length+=Math.Max(r.Width,r.Height);
            length-=width*(legs.Length-1);
            int score=4*length+random.Below(20)+(preferBend && legs.Length==1?37:0);
            if(score>=cost)return;
            if(swap)
            {
                start=Swap(start);end=Swap(end);
                for(int k=0;k<legs.Length;k++)legs[k]=Swap(legs[k]);
            }
            if(reverse){(start,end)=(end,start);Array.Reverse(legs);}
            var cut=new PassageCut(start,end,legs);
            if(!Clear(i,j,cut))return;
            best=cut;cost=score;
        }

        void Facing(Site first,Site last,bool reversed,bool swap)
        {
            var u=swap?Swap(first.Bounds):first.Bounds;
            var v=swap?Swap(last.Bounds):last.Bounds;
            int gap=v.X-u.Right;
            if(gap<4)return;
            var left=Doors(first,swap?0:1,swap?1:0);
            var right=Doors(last,swap?0:-1,swap?-1:0);
            foreach(int t in left.Intersect(right))
                Consider(new(u.Right,t,1,0),new(v.X,t,-1,0),[new(u.Right,t,gap,width)],reversed,swap);
            if(straightOnly || gap<width+4)return;
            // A staggered path meets both walls at right angles.
            foreach(int y in left.Take(5))
            foreach(int z in right.Take(5))
            {
                if(Math.Abs(y-z)<2)continue;
                int x=Between(u.Right+2,v.X-width-2);
                Consider(new(u.Right,y,1,0),new(v.X,z,-1,0),[
                    new(u.Right,y,x+width-u.Right,width),
                    new(x,Math.Min(y,z),width,Math.Abs(y-z)+width),
                    new(x,z,v.X-x,width)],reversed,swap);
            }
        }

        void Elbow(Site first,Site last,bool reversed)
        {
            var u=first.Bounds;var v=last.Bounds;
            int dx=Math.Sign(v.CenterX-u.CenterX),dy=Math.Sign(u.CenterY-v.CenterY);
            if(dx==0 || dy==0)return;
            int x=dx>0?u.Right:u.X, y=dy>0?v.Bottom:v.Y;
            var cols=Doors(last,0,dy).Where(t=>dx>0?t>=x+2:t+width<=x-2).Take(5).ToArray();
            if(cols.Length==0)return;
            foreach(int row in Doors(first,dx,0).Where(t=>dy>0?t>=y+2:t+width<=y-2).Take(5))
            foreach(int col in cols)
            {
                int left=Math.Min(x,col),top=Math.Min(y,row);
                Consider(new(x,row,dx,0),new(col,y,0,dy),[
                    new(left,row,Math.Max(x,col+width)-left,width),
                    new(col,top,width,Math.Max(y,row+width)-top)],reversed,false);
            }
        }
        Facing(a,b,false,false);Facing(b,a,true,false);
        Facing(a,b,false,true);Facing(b,a,true,true);
        if(!straightOnly){Elbow(a,b,false);Elbow(b,a,true);}
        return best;
    }

    private bool Connect()
    {
        var labels=Enumerable.Range(0,count).ToArray();
        int target=count-1+request.Loops;
        bool mirrored=layout==FloorLayout.Mirror;
        int half=count/2;
        int Other(int i)=>i<half?i+half:i<2*half?i-half:i;
        void Take(Edge e)
        {
            int a=labels[e.A],b=labels[e.B];
            for(int i=0;i<count;i++)if(labels[i]==b)labels[i]=a;
            edges.Add(e);
        }

        var pairs=new List<(int A,int B,int Weight)>();
        for(int i=0;i<count;i++)
        for(int j=i+1;j<count;j++)
        {
            if(mirrored && (i>=half || j>=half && j!=i+half && j!=half*2))continue;
            var a=sites[i];var b=sites[j];
            int dx=Math.Abs(a.Bounds.CenterX-b.Bounds.CenterX);
            int dy=Math.Abs(a.Bounds.CenterY-b.Bounds.CenterY);
            int weight=3*(dx+dy)-Math.Min(dx,dy)+random.Below(layout==FloorLayout.Ruins?39:24);
            if(dense)weight+=4*Math.Min(dx,dy);
            if(layout==FloorLayout.Axis && a.Band==1 && b.Band==1)weight-=65;
            if(layout==FloorLayout.Cloister && a.Band!=b.Band && Math.Abs(a.Band-b.Band)!=2)weight-=32;
            if(mirrored && j==i+half)weight+=80;
            pairs.Add((i,j,weight));
        }
        var ordered=pairs.OrderBy(p=>p.Weight).ToArray();
        for(int phase=0;phase<=1;phase++)
        {
            foreach(var (a,b,_) in ordered)
            {
                if(edges.Count==target)break;
                if(phase==0 && labels[a]==labels[b] || phase==1 && edges.Exists(e=>e.A==a && e.B==b))continue;
                bool bridge=mirrored && b==a+half;
                bool pair=mirrored && !bridge;
                if(pair && edges.Count+2>target)continue;
                var cut=Route(a,b,bridge);
                if(cut==null)continue;
                if(pair)
                {
                    var other=Reflect(cut);
                    if(!Clear(Other(a),Other(b),other) ||
                        other.Legs.Any(x=>cut.Legs.Any(y=>Touch(x,y))))continue;
                    Take(new(Other(a),Other(b),other));
                }
                Take(new(a,b,cut));
            }
            if(labels.Any(x=>x!=labels[0]))return false;
        }
        return edges.Count==target;
    }
}

public sealed partial class FloorPlanner
{
    private FloorPlan Finish(bool compact=false)
    {
        TileRect TransformRect(TileRect r)
        {
            if(flip)r=r with {Y=size-r.Bottom};
            return transpose?Swap(r):r;
        }
        Threshold TransformDoor(Threshold d)
        {
            if(flip)d=d with {Y=size-d.Y-(d.Dy==0?width:0),Dy=-d.Dy};
            return transpose?Swap(d):d;
        }
        // Assign room zero after routing. Favour a peripheral entrance with one or two exits.
        var degree=new int[count];
        foreach(var e in edges){degree[e.A]++;degree[e.B]++;}
        int Score(int i)
        {
            var s=sites[i];var r=s.Bounds;
            int distance=Math.Abs(2*r.CenterX-size)+Math.Abs(2*r.CenterY-size);
            return distance/3-13*degree[i]+Math.Min(r.Width*r.Height,250)/5+
                (s.Cut.Form==RoomForm.Hall?0:17)+random.Below(60);
        }
        var ids=Enumerable.Range(0,count).ToArray();
        int entry=ids.MaxBy(Score);
        (ids[entry],ids[0])=(ids[0],ids[entry]);
        var chambers=new Chamber[count];
        var cuts=new RoomCut[count];
        foreach(int i in ids)
        {
            var site=sites[i];
            int id=ids[i];
            chambers[id]=new(id,TransformRect(site.Bounds),site.Height);
            cuts[id]=new(site.Cut.Form,site.Cut.Parts.Select(TransformRect).ToArray());
        }
        var links=new List<Passage>();
        var routes=new List<PassageCut>();
        foreach(var edge in edges)
        {
            var legs=edge.Cut.Legs.Select(TransformRect).ToArray();
            int x=legs.Min(r=>r.X),y=legs.Min(r=>r.Y);
            var box=new TileRect(x,y,legs.Max(r=>r.Right)-x,legs.Max(r=>r.Bottom)-y);
            var start=TransformDoor(edge.Cut.Start);
            links.Add(new(ids[edge.A],ids[edge.B],box,start.HorizontalTravel));
            routes.Add(new(start,TransformDoor(edge.Cut.End),legs));
        }
        return new(size,chambers,links)
        {
            Carving=new(layout,cuts,routes){Compact=compact}
        };
    }

    // Very dense combinations can exhaust the available independent doorways. Build a
    // connected, dimensioned reserve with certified opposing landings and exactly the
    // requested cycle rank. Expose the fallback through the Compact flag.
    private FloorPlan Compact()
    {
        sites.Clear();edges.Clear();voidArea=null;
        int cols=(int)Math.Ceiling(Math.Sqrt(count)),rows=(count+cols-1)/cols;
        int[] Axes(int n)
        {
            var result=new int[n];
            for(int i=0;i<n;i++)result[i]=(2*i+1)*size/(2*n)+Between(-1,1);
            return result;
        }
        var xs=Axes(cols);var ys=Axes(rows);
        var possible=new List<Edge>();
        for(int i=0;i<count;i++)
        {
            int x=xs[i%cols],y=ys[i/cols];
            int rx=Between(5,Math.Min(9,(size/cols-7)/2)),ry=Between(5,Math.Min(9,(size/rows-7)/2));
            var box=new TileRect(x-rx,y-ry,2*rx+1,2*ry+1);
            RoomForm[] forms=[RoomForm.Octagon,RoomForm.Cross,RoomForm.Hall,RoomForm.Court];
            var shape=forms[random.Below(rx>=6 && ry>=6?4:3)];
            sites.Add(new(box,Shape(box,shape,false,false),Between(-1,1),0));
            if(i%cols!=0)
            {
                int from=sites[i-1].Bounds.Right,t=y-width/2;
                possible.Add(new(i-1,i,new(new(from,t,1,0),new(box.X,t,-1,0),[new(from,t,box.X-from,width)])));
            }
            if(i>=cols)
            {
                int from=sites[i-cols].Bounds.Bottom,t=x-width/2;
                possible.Add(new(i-cols,i,new(new(t,from,0,1),new(t,box.Y,0,-1),[new(t,from,width,box.Y-from)])));
            }
        }
        random.Shuffle(possible);
        var label=Enumerable.Range(0,count).ToArray();
        foreach(var e in possible)
        {
            int a=label[e.A],b=label[e.B];
            if(a==b)continue;
            for(int i=0;i<count;i++)if(label[i]==b)label[i]=a;
            edges.Add(e);
        }
        edges.AddRange(possible.Except(edges).Take(request.Loops));
        return Finish(true);
    }
}

public static partial class SpatialModules
{
    private static TileRect Envelope(TileRect core,IReadOnlyList<TileRect> wings)
    {
        int left=core.X,right=core.Right,top=core.Y,bottom=core.Bottom;
        foreach(var w in wings)
        {
            left=Math.Min(left,w.X);right=Math.Max(right,w.Right);
            top=Math.Min(top,w.Y);bottom=Math.Max(bottom,w.Bottom);
        }
        return new(left,top,right-left,bottom-top);
    }

    // A wing is a real floor extension, attached to the core of a single chamber.
    // Keep the wing one tile clear of other lots or any passage. This also
    // prevents a diagonal corner from becoming an accidental connection.
    private static IReadOnlyList<TileRect> ReserveWings(FloorRequest request,Chamber room,
        InteriorPattern pattern,List<TileRect> occupied)
    {
        var core=room.Bounds;
        var additions=new List<TileRect>();
        var rng=new LayoutRandom(request.Seed,0x57494e00+(uint)room.Id);
        var sides=new List<int>{0,1,2,3};
        rng.Shuffle(sides);
        int count=pattern switch
        {
            InteriorPattern.RaisedCourt or InteriorPattern.Processional=>3,
            InteriorPattern.Cells or InteriorPattern.Baffles=>1,
            _=>2
        };
        bool Clear(TileRect b)
        {
            if(b.X<2 || b.Y<2 || b.Right>request.Size-2 || b.Bottom>request.Size-2)return false;
            foreach(var other in occupied)
                if(other!=core && b.X<=other.Right && b.Right>=other.X &&
                    b.Y<=other.Bottom && b.Bottom>=other.Y)return false;
            return true;
        }
        foreach(int side in sides)
        {
            bool vertical=side<2;
            int extent=vertical?core.Height:core.Width;
            var span=Math.Min(extent-2,pattern switch
            {
                InteriorPattern.TwinBasins=>6,InteriorPattern.StackRows=>8,
                InteriorPattern.Baffles=>5,_=>7
            });
            for(int depth=pattern==InteriorPattern.Processional?6:5;depth>=2;depth--)
            {
                int start=(vertical?core.Y:core.X)+(extent-span)/2;
                TileRect next=side switch
                {
                    0=>new(core.X-depth,start,depth,span),
                    1=>new(core.Right,start,depth,span),
                    2=>new(start,core.Y-depth,span,depth),
                    _=>new(start,core.Bottom,span,depth)
                };
                additions.Add(next);
                if(Clear(next))break;
                additions.RemoveAt(additions.Count-1);
            }
            if(additions.Count==count)break;
        }
        if(additions.Count>0)occupied.Add(Envelope(core,additions));
        return additions.AsReadOnly();
    }
}

/// <summary>Structural requests in tile space. No scene, material, actor or rendering references.</summary>
public enum InteriorPattern
{
    TwinBasins, StackRows, Cells, RaisedCourt, Processional, Baffles,
    FourWells, Canals, Rotunda, Spiral
}
public enum Structure { Basin, Shelf, Grille, Dais, Column, Screen, Monument }
public sealed record Solid(Structure Kind,TileRect Bounds);
public sealed record InteriorModule(int Room,InteriorPattern Pattern,bool AlongX,TileRect Core,
    IReadOnlyList<TileRect> Wings,IReadOnlyList<Solid> Solids)
{
    public IndoorPortal? Portal {get;init;}
}
public sealed record InteriorResult(FloorPlan Plan, IReadOnlyList<InteriorModule> Modules,string Distribution);

/// <summary>Reserve distinct rooms before dressing. The dry floor, including the accessible
/// strip inside every gate, is measured after orientation and used by both assembly and navigation.</summary>
public static partial class SpatialModules
{
    public static InteriorResult Plan(FloorRequest request,FloorLayout layout=FloorLayout.Auto,
        IReadOnlyList<InteriorPattern>? program=null)
    {
        var basePlan=FloorPlanner.BuildForModules(request,layout,out string distribution);
        var original=basePlan.Carving!;
        var cuts=original.Rooms.ToArray();
        var rooms=basePlan.Rooms.ToArray();
        var occupied=rooms.Select(r=>r.Bounds).ToList();
        occupied.AddRange(original.Passages.SelectMany(c=>c.Legs));
        var modules=new List<InteriorModule>();
        // Two landing rows on each side plus five structural tiles. A mirrored
        // floor with 19 chambers may have a long but only eight-tile-wide cap.
        // Keep its original floor: it cannot host every module or a 3-wide dais.
        var candidates=basePlan.Rooms.Where(r=>Math.Min(r.Bounds.Width,r.Bounds.Height)>=9).ToList();
        var rng=new LayoutRandom(request.Seed,0x5633504c);
        var pool=Enum.GetValues<InteriorPattern>().Where(p=>!Water(p)).ToList();
        rng.Shuffle(pool);
        int budget=request.Rooms<11?4:request.Rooms<14?5:6;
        // The default program guarantees exactly one water fixture. Authors can
        // supply a different, non-repeating list and skip water entirely.
        var wet=Enum.GetValues<InteriorPattern>().Where(Water).ToArray();
        pool.Insert(0,wet[rng.Below(wet.Length)]);
        if(program!=null && (program.Count>request.Rooms || program.Count==0 || program.Distinct().Count()!=program.Count ||
            program.Any(p=>!Enum.IsDefined(p))))throw new ArgumentException("Invalid or duplicate module.",nameof(program));
        if(candidates.Count<(program?.Count??budget))throw new InvalidOperationException("Insufficient room for reserved modules.");
        foreach(var pattern in program??pool.Take(budget).ToArray())
        {
            int Score(Chamber r)
            {
                var b=r.Bounds;
                int degree=basePlan.Links.Count(e=>e.From==r.Id || e.To==r.Id);
                int span=Math.Min(b.Width,b.Height), length=Math.Max(b.Width,b.Height);
                int role=pattern switch
                {
                    InteriorPattern.RaisedCourt=>degree==1?90:0,
                    InteriorPattern.Baffles or InteriorPattern.Spiral=>degree>=2?80:0,
                    InteriorPattern.Processional=>length*7+degree*9,
                    InteriorPattern.TwinBasins or InteriorPattern.FourWells or InteriorPattern.Canals=>span*10+(span>=13?100:0),
                    InteriorPattern.Rotunda=>span*7+(degree>=3?50:0),
                    InteriorPattern.StackRows=>span*6,
                    _=>length*4+(degree<=2?40:0)
                };
                return role+length+span+rng.Below(26);
            }
            var room=candidates.MaxBy(Score);
            candidates.Remove(room);
            var wings=ReserveWings(request,room,pattern,occupied);
            var spec=Compile(room,pattern,rng.Below(2)==1,wings);
            rooms[room.Id]=room with {Bounds=Envelope(room.Bounds,wings)};
            foreach(var i in Enumerable.Range(0,basePlan.Links.Count))
            {
                var link=basePlan.Links[i];
                if(room.Id!=link.From && room.Id!=link.To)continue;
                var d=link.From==room.Id?original.Passages[i].Start:original.Passages[i].End;
                for(int t=0;t<request.CorridorWidth;t++)
                {
                    var p=d.Inside(t);
                    if(!spec.Cut.Contains(p.X,p.Y) || !spec.Cut.Contains(p.X-d.Dx,p.Y-d.Dy))
                        throw new InvalidOperationException($"Module covers a landing in room {room.Id}.");
                }
            }
            cuts[room.Id]=spec.Cut;
            modules.Add(spec.Module);
        }
        return new(basePlan with{Rooms=rooms,Carving=original with{Rooms=cuts}},modules.AsReadOnly(),distribution);
    }

    public static bool Water(InteriorPattern pattern)=>pattern is
        InteriorPattern.TwinBasins or InteriorPattern.FourWells or InteriorPattern.Canals;

    private static (InteriorModule Module,RoomCut Cut) Compile(Chamber room,InteriorPattern pattern,bool flip,
        IReadOnlyList<TileRect> wings)
    {
        var b=room.Bounds;
        bool along=b.Width>b.Height || b.Width==b.Height && flip;
        int l=along?b.Width:b.Height,w=along?b.Height:b.Width;
        var solids=new List<Solid>();
        void Add(Structure type,int x,int y,int len,int depth)
        {
            if(flip)x=l-x-len;
            if(len<=0 || depth<=0 || x<2 || y<2 || x+len>l-2 || y+depth>w-2)
                throw new InvalidOperationException($"Module exceeds its usable footprint {pattern} in {b}.");
            var r=along?new TileRect(b.X+x,b.Y+y,len,depth):new TileRect(b.X+y,b.Y+x,depth,len);
            solids.Add(new(type,r));
        }
        switch(pattern)
        {
            case InteriorPattern.TwinBasins:
                if(w<11) Add(Structure.Basin,2,3,l-4,w-6);
                else
                {
                    int d=Math.Max(2,(w-7)/2);
                    Add(Structure.Basin,2,2,l-4,d);
                    Add(Structure.Basin,2,w-d-2,l-4,d);
                }
                break;
            case InteriorPattern.StackRows:
                for(int y=2;y<=w-3;y+=3)
                {
                    if(l>=13)
                    {
                        int run=(l-7)/2;
                        Add(Structure.Shelf,2,y,run,1);
                        Add(Structure.Shelf,l-2-run,y,run,1);
                    }
                    else Add(Structure.Shelf,2,y,l-4,1);
                }
                break;
            case InteriorPattern.FourWells:
                int basinWidth=Math.Max(2,(w-7)/2),basinLength=Math.Max(2,(l-7)/2);
                foreach(int x in new[]{2,l-2-basinLength})
                foreach(int y in new[]{2,w-2-basinWidth})
                    Add(Structure.Basin,x,y,basinLength,basinWidth);
                break;
            case InteriorPattern.Canals:
                int channels=Math.Clamp((l-1)/4,2,4);
                int size=Math.Max(2,(l-4-2*(channels-1))/channels);
                for(int j=0;j<channels;j++)
                    Add(Structure.Basin,2+j*(l-4-size)/(channels-1),j%2==0?2:4,size,w-6);
                break;
            case InteriorPattern.Rotunda:
                int cx=(l-1)/2,cy=(w-1)/2;
                int radius=Math.Min(cx,cy)-2;
                int diag=Math.Max(1,(radius*7+5)/10);
                foreach(int side in new[]{-1,1})
                {
                    Add(Structure.Column,cx+radius*side,cy,1,1);
                    Add(Structure.Column,cx,cy+radius*side,1,1);
                    if(radius<=2)continue; // diagonal corner contact would seal the centre
                    foreach(int sign in new[]{-1,1})
                        Add(Structure.Column,cx+diag*side,cy+diag*sign,1,1);
                }
                break;
            case InteriorPattern.Spiral:
                Add(Structure.Screen,2,2,l-4,1);
                Add(Structure.Screen,2,3,1,w-6);
                Add(Structure.Screen,2,w-3,l-4,1);
                Add(Structure.Screen,l-3,3,1,w-8);
                if(l>=12 && w>=11)Add(Structure.Screen,5,5,l-10,1);
                break;
            case InteriorPattern.Cells:
                int depth=Math.Max(1,(w-7)/2);
                foreach(int side in new[]{2,w-depth-2})
                {
                    Add(Structure.Grille,2,side+(side==2?0:depth-1),l-4,1);
                    for(int x=2;depth>1 && x<=l-3;x+=3)
                        Add(Structure.Grille,x,side+(side==2?1:0),1,depth-1);
                }
                break;
            case InteriorPattern.RaisedCourt:
                int courtLength=Math.Min(l-6,9),courtDepth=Math.Min(w-6,5);
                Add(Structure.Monument,(l-courtLength)/2,(w-courtDepth)/2,courtLength,courtDepth);
                break;
            case InteriorPattern.Processional:
                int stage=Math.Min(4,Math.Max(2,l/5));
                Add(Structure.Dais,l-stage-2,2,stage,w-4);
                int inset=Math.Max(2,w/2-3);
                for(int x=2;x<=l-stage-5;x+=3)
                    foreach(int y in new[]{inset,w-inset-1})Add(Structure.Column,x,y,1,1);
                break;
            case InteriorPattern.Baffles:
                int runLength=Math.Max(3,(w-4)*2/3);
                for(int x=2,k=0;x<=l-3;x+=4,k++)
                    Add(Structure.Screen,x,k%2==0?2:w-2-runLength,1,runLength);
                break;
        }
        var module=new InteriorModule(room.Id,pattern,along,b,wings,solids.AsReadOnly());
        return (module,FloorCut(module));
    }

    private static RoomCut FloorCut(InteriorModule module)
    {
        var b=module.Core;
        var parts=new List<TileRect>();
        for(int y=b.Y;y<b.Bottom;y++)
        {
            bool Walk(int x)=>!module.Solids.Any(s=>s.Bounds.Contains(x,y));
            for(int x=b.X;x<b.Right;)
            {
                if(!Walk(x)){x++;continue;}
                int start=x;
                while(x<b.Right && Walk(x))x++;
                int old=parts.FindIndex(p=>p.X==start && p.Width==x-start && p.Bottom==y);
                if(old<0)parts.Add(new(start,y,x-start,1));
                else parts[old]=parts[old] with {Height=parts[old].Height+1};
            }
        }
        parts.AddRange(module.Wings);
        return new(RoomForm.Hall,parts.AsReadOnly());
    }
}

public enum IndoorVariant { Canal, Partition, SideHall }
public sealed record IndoorRequest(IndoorVariant Variant,int QuarterTurns=0,int? Room=null,int OffsetX=0,int OffsetY=0);

/// <summary>Opening is a tile strip, normal points out of the inner chamber.</summary>
public sealed record IndoorPortal(int Room,IndoorVariant Variant,int QuarterTurns,
    int AnchorX,int AnchorY,TileRect Opening,int Dx,int Dy,int TileSize)
{
    public string Id=>$"room-{Room}-{Variant}-{QuarterTurns}";
    [JsonIgnore] public Vector2 Center=>new((Opening.CenterX+.5f)*TileSize,(Opening.CenterY+.5f)*TileSize);
    [JsonIgnore] public Vector2 Inner=>Center-new Vector2(Dx,Dy)*TileSize;
    [JsonIgnore] public Vector2 Outer=>Center+new Vector2(Dx,Dy)*TileSize;

    /// <summary>Full aperture on the Atlas pathing grid, including the arch jambs.</summary>
    public IEnumerable<int> CellIndices(int gridWidth)
    {
        for(int y=Opening.Y*4;y<Opening.Bottom*4;y++)
        for(int x=Opening.X*4;x<Opening.Right*4;x++)yield return y*gridWidth+x;
    }

    /// <summary>Count only a complete traversal in either direction on an already validated route.</summary>
    public bool Crosses(IReadOnlyList<Vector2> trace)
    {
        var normal=new Vector2(Dx,Dy);
        var tangent=new Vector2(-Dy,Dx);
        float half=TileSize*.5f;
        int entered=0;
        for(int i=1;i<trace.Count;i++)
        {
            var p=trace[i-1]-Center;
            var q=trace[i]-Center;
            float a=Vector2.Dot(p,normal),b=Vector2.Dot(q,normal);
            int direction=Math.Sign(b-a);
            bool InSpan(Vector2 point)=>Math.Abs(Vector2.Dot(point,tangent))<3*half;
            bool InFace(float face)=>InSpan(Vector2.Lerp(p,q,(face-a)/(b-a)));
            if(direction!=0 && direction*a<=-half && direction*b>-half)
                entered=InFace(-direction*half)?direction:0;
            if(Math.Abs(b)<half && !InSpan(q))entered=0;
            if(direction!=0 && direction*a<half && direction*b>=half)
            {
                if(entered==direction && InFace(direction*half))return true;
                entered=0;
            }
        }
        return false;
    }
}

public static partial class SpatialModules
{
    public static InteriorResult WithPortal(InteriorResult source,IndoorRequest request,int tileSize)
    {
        if(request.QuarterTurns is <0 or >3)
            throw new InvalidDataException("Indoor quarterTurns must be in [0,3].");
        var original=source.Modules.Where(m=>request.Room==null || request.Room==m.Room)
            .MaxBy(m=>Math.Min(m.Core.Width,m.Core.Height))
            ??throw new InvalidDataException($"Room {request.Room} has no reserved module.");
        var core=original.Core;
        // Check the complete seven-tile square before allocating any cuts or changing terrain.
        var plan=source.Plan;
        if(request.OffsetX<3-core.CenterX || request.OffsetX>=plan.Size-core.CenterX-3 ||
           request.OffsetY<3-core.CenterY || request.OffsetY>=plan.Size-core.CenterY-3)
            throw new InvalidDataException($"Indoor footprint outside map in room {original.Room}.");
        int cx=core.CenterX+request.OffsetX,cy=core.CenterY+request.OffsetY;
        if(!core.Contains(cx-5,cy-5) || !core.Contains(cx+5,cy+5))
        {
            foreach(var room in plan.Rooms)
            {
                var b=room.Bounds;
                if(room.Id!=original.Room && cx-3<b.Right && cx+3>=b.X && cy-3<b.Bottom && cy+3>=b.Y)
                    throw new InvalidDataException($"Indoor footprint overlaps room {room.Id} at {cx},{cy}.");
            }
            // Keep two landing rows free along every face of the core.
            throw new InvalidDataException($"Indoor footprint leaves room {original.Room} or covers a reserved landing at {cx},{cy}.");
        }
        int turns=(request.QuarterTurns+(request.Variant switch
        {
            IndoorVariant.Canal=>0,IndoorVariant.Partition=>2,IndoorVariant.SideHall=>3,
            _=>throw new InvalidDataException("Unknown indoor variant.")
        }))%4;
        TileRect Rotate(int x,int y,int w,int h)
        {
            for(int i=0;i<turns;i++)(x,y,w,h)=(1-y-h,x,h,w);
            return new(cx+x,cy+y,w,h);
        }

        var solids=new List<Solid>();
        void Wall(int x,int y,int w,int h)=>solids.Add(new(Structure.Screen,Rotate(x,y,w,h)));
        bool canal=request.Variant==IndoorVariant.Canal;
        solids.Add(new(canal?Structure.Basin:Structure.Screen,Rotate(-3,-3,canal?2:1,7)));
        int left=canal?-1:-2;
        Wall(left,-3,4-left,1);
        Wall(left,3,4-left,1);
        Wall(3,-2,1,1);
        Wall(3,2,1,1);
        if(request.Variant==IndoorVariant.SideHall)
            solids.Add(new(Structure.Grille,Rotate(-1,-2,1,3)));

        if(!Rotate(-2,-2,5,5).Contains(core.CenterX,core.CenterY) ||
            solids.Any(s=>s.Bounds.Contains(core.CenterX,core.CenterY)))
            throw new InvalidDataException($"Indoor footprint conflicts with fixed anchor in room {original.Room}.");
        var gate=Rotate(3,-1,1,3);
        var portal=new IndoorPortal(original.Room,request.Variant,request.QuarterTurns,core.CenterX,core.CenterY,gate,
            Math.Sign(gate.CenterX-cx),Math.Sign(gate.CenterY-cy),tileSize);
        var module=original with{Solids=solids.AsReadOnly(),Portal=portal};
        var cuts=plan.Carving!.Rooms.ToArray();
        cuts[module.Room]=FloorCut(module);
        return source with
        {
            Plan=plan with{Carving=plan.Carving with{Rooms=cuts}},
            Modules=source.Modules.Select(m=>m.Room==module.Room?module:m).ToArray()
        };
    }
}
