#nullable disable
// Test-only source oracle, copied from AppCheckConnection/Data.cs, GetCrosses through getFastonPosition.
using ArgumentMap.Tests.LegacyConnectivityReference.Model;
namespace ArgumentMap.Tests.LegacyConnectivityReference;
internal partial class Data
{
    public Dictionary<Model.MapGo.passedRoad, Model.SaveRoad.RoadInfo> roads = new();
        internal void GetCrosses(string roadCode, double limit, out List<string> roadCodes, out List<double> limits)
        {
            roadCodes = new List<string>();
            limits = new List<double>();
            int startRoadOrder = 0;
            while (this.roads.ContainsKey(new Model.MapGo.passedRoad(roadCode, startRoadOrder)))
            {
                var c1 = this.roads[new Model.MapGo.passedRoad(roadCode, startRoadOrder)].Cross1;
                checkCross(c1, roadCode, limit, ref roadCodes, ref limits);
                var c2 = this.roads[new Model.MapGo.passedRoad(roadCode, startRoadOrder)].Cross2;
                checkCross(c2, roadCode, limit, ref roadCodes, ref limits);
                startRoadOrder++;
            }

        }

        private void checkCross(SaveRoad.DictCross[] c1, string roadCode, double limit, ref List<string> roadCodes, ref List<double> limits)
        {
            for (int i = 0; i < c1.Length; i++)
            {
                //if (c1[i].CrossState == 1) 
                //{
                if (c1[i].CrossState == 1)
                    checkCrossOfIndex(roadCode, limit, c1[i].RoadCode1, c1[i].RoadOrder1 + c1[i].Percent1, c1[i].RoadCode2, c1[i].RoadOrder2, c1[i].Percent2, ref roadCodes, ref limits);
                else if (c1[i].CrossState == 3)//新道路的入口在cross  roadCode2上，入口在roadCode1上；
                    checkCrossOfIndex(roadCode, limit, c1[i].RoadCode1, c1[i].RoadOrder1 + c1[i].Percent1, c1[i].RoadCode2, c1[i].RoadOrder2, c1[i].Percent2, ref roadCodes, ref limits);
                //}
                if (c1[i].CrossState == 1)
                    checkCrossOfIndex(roadCode, limit, c1[i].RoadCode2, c1[i].RoadOrder2 + c1[i].Percent2, c1[i].RoadCode1, c1[i].RoadOrder1, c1[i].Percent1, ref roadCodes, ref limits);
                else if (c1[i].CrossState == 2)
                    checkCrossOfIndex(roadCode, limit, c1[i].RoadCode2, c1[i].RoadOrder2 + c1[i].Percent2, c1[i].RoadCode1, c1[i].RoadOrder1, c1[i].Percent1, ref roadCodes, ref limits);
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="roadCode">用于判断是否为要检验</param>
        /// <param name="limit">用于判断是否为要检验</param>
        /// <param name="crossRoadCodeEqual">用于判断是否为要检验</param>
        /// <param name="crossRoadOrderAndPercent">用于判断是否为要检验</param>
        /// <param name="crossAnotherRoadCode"></param>
        /// <param name="crossAnotherRoadOrder"></param>
        /// <param name="crossAnotherPercent"></param>
        /// <param name="roadCodes"></param>
        /// <param name="limits"></param>
        private void checkCrossOfIndex(string roadCode, double limit, string crossRoadCodeEqual, double crossRoadOrderAndPercent, string crossAnotherRoadCode, int crossAnotherRoadOrder, double crossAnotherPercent, ref List<string> roadCodes, ref List<double> limits)
        {
            if (roadCode == crossRoadCodeEqual)
            {
                if (crossRoadOrderAndPercent > limit)
                {
                    roadCodes.Add(crossAnotherRoadCode);
                    if (this.roads[new Model.MapGo.passedRoad(crossAnotherRoadCode, crossAnotherRoadOrder)].CarInOpposeDirection == 0)
                    {
                        limits.Add(crossAnotherRoadOrder + crossAnotherPercent);
                    }
                    else
                    {
                        limits.Add(0);
                    }
                }
            }
        }

        internal void getFastonPosition(string roadCode, double limit, out List<string> fastonPositionPass)
        {
            fastonPositionPass = new List<string>();
            int startRoadOrder = 0;
            while (this.roads.ContainsKey(new Model.MapGo.passedRoad(roadCode, startRoadOrder)))
            {
                var ps = this.roads[new Model.MapGo.passedRoad(roadCode, startRoadOrder)].PassShop;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (ps[i].RoadOrder + ps[i].RoadPercent > limit)
                    {
                        fastonPositionPass.Add(ps[i].FastenPositionID);
                    }
                }
                startRoadOrder++;
            }
        }

}