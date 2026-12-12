using System;
using System.Drawing;

namespace LanHandoff
{
    internal static class Topology
    {
        // Pick a connected position, with no overlaps. All geometry uses display pixels.
        public static Rectangle Snap(Rectangle wanted, Rectangle[] boxes, int skip, int magnet)
        {
            Rectangle best = Rectangle.Empty;
            double score = double.MaxValue;
            foreach (Rectangle anchor in boxes)
            {
                if (anchor.IsEmpty || (skip >= 0 && anchor == boxes[skip])) continue;
                for (int edge=0; edge<4; edge++)
                {
                    bool v=edge<2;
                    int a=v?anchor.Top:anchor.Left, b=v?anchor.Bottom:anchor.Right;
                    int length=v?wanted.Height:wanted.Width;
                    int pos=v?wanted.Y:wanted.X;
                    int overlap=Math.Max(1,Math.Min(length,b-a)/10);
                    int along=Math.Max(a-length+overlap,Math.Min(b-overlap,pos));
                    foreach (int stop in new[]{a,b-length,(a+b-length)/2})
                        if(Math.Abs(along-stop)<=magnet){ along=stop; break; }
                    for(int k=-1;k<boxes.Length*2;k++)
                    {
                        int t=along;
                        if(k>=0)
                        {
                            var other=boxes[k/2];
                            if(other.IsEmpty || k/2==skip) continue;
                            t=k%2==0?(v?other.Bottom:other.Right):(v?other.Top:other.Left)-length;
                            if(t<a-length+overlap || t>b-overlap) continue;
                        }
                        var r=wanted;
                        r.Location=v ? new Point(edge==0?anchor.Left-r.Width:anchor.Right,t)
                                     : new Point(t,edge==2?anchor.Top-r.Height:anchor.Bottom);
                        double dx=r.X-wanted.X,dy=r.Y-wanted.Y;
                        if(dx*dx+dy*dy>=score) continue;
                        bool fits=true;
                        for(int j=0;j<boxes.Length;j++)
                            if(j!=skip && !boxes[j].IsEmpty && r.IntersectsWith(boxes[j])) { fits=false; break; }
                        if(fits) { best=r; score=dx*dx+dy*dy; }
                    }
                }
            }
            return best;
        }

        public static int Neighbor(Rectangle[] boxes, int from, int edge, int at, out int relative)
        {
            var r=boxes[from];
            relative=0;
            if(r.IsEmpty) return -1;
            Point p=ScreenEdge.Across(r,edge,ScreenEdge.Entry(r,edge,at));
            for(int i=0;i<boxes.Length;i++)
                if(i!=from && boxes[i].Contains(p))
                {
                    relative=ScreenEdge.Position(boxes[i],edge,p);
                    return i;
                }
            return -1;
        }
    }

    internal sealed partial class ScreenGroup
    {
        public int Index(LinkedScreen peer) { return peer==null ? -1 : Array.IndexOf(_slots,peer); }
        public Rectangle[] Boxes(Size home,int source)
        {
            var boxes=new Rectangle[5];
            boxes[0]=new Rectangle(Point.Empty,home);
            // Attach the nearest pending display first, independent of connection order.
            for(int n=0;n<Count;n++)
            {
                double best=double.MaxValue;
                int id=-1;
                Rectangle found=Rectangle.Empty;
                for(int i=0;i<4;i++)
                {
                    var peer=_slots[i];
                    if(peer==null || !boxes[i+1].IsEmpty) continue;
                    var plan=peer.Device.Layout;
                    if(plan.Source!=source) continue;
                    var sizes=peer.Client.Displays;
                    var r=plan.Place(home,sizes[Placement.Index(plan.Destination,sizes.Length)],peer.Side);
                    // Keep legacy edge assignments reachable when displays are taller/wider than home.
                    if(!plan.Free && Count>1)
                    {
                        if((int)peer.Side<2 && r.Height>home.Height) { r.Width=Math.Max(1,(int)((long)r.Width*home.Height/r.Height)); r.Height=home.Height; r.Y=0; }
                        if((int)peer.Side>=2 && r.Width>home.Width) { r.Height=Math.Max(1,(int)((long)r.Height*home.Width/r.Width)); r.Width=home.Width; r.X=0; }
                        if(peer.Side==PeerPlacement.Left) r.X=-r.Width;
                        if(peer.Side==PeerPlacement.Above) r.Y=-r.Height;
                    }
                    if(plan.Free) r.Location=new Point(plan.X,plan.Y);
                    var snap=Topology.Snap(r,boxes,-1,0);
                    double x=snap.X-r.X,y=snap.Y-r.Y;
                    if(x*x+y*y<best) { best=x*x+y*y; id=i+1; found=snap; }
                }
                if(id<0) break;
                boxes[id]=found;
            }
            return boxes;
        }

        public LinkedScreen Crossing(Rectangle bounds,Point p,int lastX,int lastY,int source=0)
        {
            int edge=p.X>=bounds.Right-2 && p.X>lastX?1:p.X<=bounds.Left+1 && p.X<lastX?0:
                p.Y<=bounds.Top+1 && p.Y<lastY?2:p.Y>=bounds.Bottom-2 && p.Y>lastY?3:-1;
            if(edge<0) return null;
            int relative;
            int i=Topology.Neighbor(Boxes(bounds.Size,source),0,edge,ScreenEdge.Position(bounds,edge,p),out relative);
            return i<1?null:_slots[i-1];
        }
    }
}
