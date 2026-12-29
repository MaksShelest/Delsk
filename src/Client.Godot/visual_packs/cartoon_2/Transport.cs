using Godot;

public static partial class WorldArt
{
    // Размеры в локальных координатах заготовок WorldArt.Machines.
    // Держим всё на той же поверхности кузова, до общего масштабирования.
    static partial void FinishFreight(Pen body,string model)
    {
        Color rubber=new("303d44"),metal=new("65767a"),glass=new("448594"),light=new("fff0be");
        void Axles(float width,float y,params float[] positions)
        {
            foreach(float z in positions)body.Cylinder(new(0,y,z),.033f,width,metal,Vector3.Right,6);
        }
        void Windows(float radius,float y,float z,float extent)
        {
            foreach(int s in new[]{-1,1})
            {
                body.Box(new(s*radius,y,z),new(.019f,.147f,extent),rubber);
                body.Box(new(s*radius,y+.004f,z),new(.023f,.117f,extent-.03f),glass);
                body.Box(new(s*radius,y-.118f,z+.036f),new(.033f,.021f,.076f),rubber);
            }
        }
        switch(model)
        {
            case "sputnik20":
                Axles(.652f,.16f,.266f);
                Windows(.268f,.375f,-.112f,.299f);
                break;
            case "sputnik_mini" or "muravey70":
                Axles(.67f,.12f,-.32f,.32f);
                Windows(.261f,.346f,-.424f,.216f);
                break;
            case "eger70":
                Axles(.76f,.16f,-.34f,.34f);
                Windows(.281f,.469f,-.178f,.32f);
                body.Box(new(0,.25f,-.542f),new(.491f,.074f,.067f),metal);
                break;
            case "extract_field":
                Axles(.64f,.18f,.12f);
                Axles(.56f,.117f,-.38f);
                Windows(.211f,.501f,-.048f,.238f);
                body.Box(new(0,.207f,-.37f),new(.216f,.103f,.31f),metal);
                for(int i=-4;i<=4;i++)
                    body.Box(new(i*.09f,.173f,-.659f),new(.029f,.038f,.121f),new("c2943c"),new(-11,0,0));
                break;
            case "extract_dairy":
                Axles(.56f,.12f,-.28f,.32f);
                Windows(.24f,.28f,-.278f,.249f);
                body.Box(new(0,.158f,.038f),new(.47f,.077f,.73f),metal);
                body.Box(new(0,.305f,-.459f),new(.407f,.135f,.027f),glass);
                body.Box(new(0,.127f,-.451f),new(.497f,.062f,.054f),rubber);
                foreach(int s in new[]{-1,1})
                    body.Cylinder(new(.174f*s,.19f,-.45f),.033f,.042f,light,Vector3.Forward,8);
                break;
            case "extract_forest":
            case "extract_mine":
                bool wood=model=="extract_forest";
                Windows(.2f,.455f,wood?-.118f:.119f,.178f);
                foreach(int s in new[]{-1,1})
                for(int i=0;i<3;i++)
                    body.Cylinder(new(s*(wood?.428f:.409f),.134f,(i-1)*.201f),.076f,.027f,metal,Vector3.Right);
                if(wood)
                {
                    body.Box(new(.002f,.598f,-.085f),new(.06f,.212f,.055f),metal,new(-14,0,0));
                    body.Box(new(.182f,.664f,-.065f),new(.229f,.084f,.075f),metal,new(0,-54,0));
                    body.Cylinder(new(.101f,.688f,-.151f),.053f,.102f,light,Vector3.Forward,8);
                    body.Box(new(0,.457f,-.289f),new(.328f,.117f,.031f),glass);
                }
                else
                {
                    body.Box(new(.05f,.54f,-.295f),new(.068f,.28f,.065f),metal,new(27,0,0));
                    body.Box(new(.05f,.277f,-.471f),new(.061f,.09f,.125f),metal);
                }
                break;
            case "trakt_d1":
                body.Box(new(0,.561f,0),new(.082f,.081f,.082f),metal);
                foreach(int side in new[]{-1,1})
                {
                    body.Box(new(.388f*side,.161f,-.412f),new(.042f,.057f,.218f),rubber);
                    body.Cylinder(new(.37f*side,.16f,-.48f),.035f,.09f,metal,Vector3.Right,8);
                }
                break;
            default:
                Axles(.82f,.16f,-.5f,.118f,.476f);
                Windows(.331f,.522f,-.479f,.278f);
                body.Box(new(0,.304f,-.599f),new(.67f,.166f,.23f),rubber);
                body.Box(new(0,.211f,-.701f),new(.72f,.077f,.09f),metal);
                body.Box(new(0,.52f,-.707f),new(.529f,.181f,.02f),glass);
                body.Box(new(0,.518f,-.722f),new(.024f,.192f,.018f),rubber);
                for(int i=0;i<3;i++)
                    body.Box(new(0,.3f+.032f*i,-.716f),new(.27f,.013f,.017f),metal);
                foreach(int s in new[]{-1,1})
                {
                    body.Cylinder(new(.242f*s,.334f,-.721f),.054f,.034f,light,Vector3.Forward,10);
                    body.Box(new(.32f*s,.564f,-.649f),new(.116f,.016f,.016f),rubber);
                    body.Box(new(.379f*s,.56f,-.649f),new(.052f,.085f,.035f),metal);
                    body.Box(new(.297f*s,.284f,.83f),new(.086f,.056f,.032f),new("c43931"));
                }
                break;
        }
    }
}
