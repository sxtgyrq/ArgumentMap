#nullable disable
using ArgumentMap.CudaObj;

namespace ArgumentMap.Tests.LegacyConnectivityReference
{
    // Test adapter only: rename new fields to the old source's field names.
    // Geographic nearest selection is replaced with squared planar distance for both implementations.
    internal partial class LegacyCheck
    {
        internal static void Load(PublishedMap map)
        {
            dt = new Data();
            Map.FastonPosition.Items = map.Positions.OrderBy(p=>p.LogicPositionID,StringComparer.Ordinal)
                .ThenBy(p=>p.RoadCode,StringComparer.Ordinal).ThenBy(p=>p.RoadOrder).Select(Fp).ToArray();
            foreach(var r in map.Roads.OrderBy(r=>r.RoadCode,StringComparer.Ordinal).ThenBy(r=>r.RoadOrder))
                dt.roads.Add(new(r.RoadCode,r.RoadOrder),new Model.SaveRoad.RoadInfo {
                    CarInOpposeDirection=r.PassInOpposeDirection,startLatitude=r.StartY,startLongitude=r.StartX,
                    Cross1=r.Cross1.Select(Cross).ToArray(),Cross2=r.Cross2.Select(Cross).ToArray(),PassShop=r.PassLogicalNodes.Select(Fp).ToArray() });
        }
        internal static bool All() => CheckConnection();
        internal static bool Pair(PublishedPosition source, PublishedPosition target) => CheckM(Fp(target),Fp(source),10000);
        internal static bool Road(string road, PublishedPosition target) => CheckM(Fp(target),road,10000);
        // Each old FP represented exactly one road position. Give each new association
        // its own ID in this test adapter; the original search bodies remain unmodified.
        private static Model.FastonPosition Fp(PublishedPosition p) => new() {FastenPositionID=$"{p.LogicPositionID}/{p.RoadCode}/{p.RoadOrder}",RoadCode=p.RoadCode,RoadOrder=p.RoadOrder,RoadPercent=(double)p.RoadPercent,Longitude=(double)p.CenterX,Latitde=(double)p.CenterY};
        private static Model.SaveRoad.DictCross Cross(PublishedCross c) => new() {RoadCode1=c.RoadCode1,RoadCode2=c.RoadCode2,RoadOrder1=c.RoadOrder1,RoadOrder2=c.RoadOrder2,Percent1=(double)c.Percent1,Percent2=(double)c.Percent2,CrossState=c.CrossState};
    }
    internal static class Console
    {
        internal static void Write(string value, int channel) { }
        internal static void WriteLine(string value, int channel=0) { }
        internal static string ReadLine() => "c";
    }
    internal static class Geography
    {
        internal static class getLengthOfTwoPoint
        {
            internal static double GetDistance(double y1,double x1,double y2,double x2) => (x1-x2)*(x1-x2)+(y1-y2)*(y1-y2);
        }
    }
}
namespace ArgumentMap.Tests.LegacyConnectivityReference.Map
{
    internal static class FastonPosition
    {
        internal static Model.FastonPosition[] Items=[];
        internal static bool Get(int index,out Model.FastonPosition item) {item=index<Items.Length?Items[index]:null;return item!=null;}
    }
}
namespace ArgumentMap.Tests.LegacyConnectivityReference.Model
{
    internal class FastonPosition
    {
        public string FastenPositionID,FastenPositionName="",RoadCode;
        public int RoadOrder;
        public double RoadPercent,Longitude,Latitde;
    }
    internal static class MapGo {internal record passedRoad(string roadCode,int roadOrder);}
    internal static class SaveRoad
    {
        internal class RoadInfo
        {
            public int CarInOpposeDirection;
            public double startLatitude,startLongitude;
            public DictCross[] Cross1,Cross2;
            public FastonPosition[] PassShop;
        }
        internal class DictCross
        {
            public string RoadCode1,RoadCode2;
            public int RoadOrder1,RoadOrder2,CrossState;
            public double Percent1,Percent2;
        }
    }
}
