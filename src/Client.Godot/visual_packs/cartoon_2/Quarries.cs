using Godot;

internal sealed partial class Countryside
{
    // Угловатые пласты породы. У жил общая ломаная граница с камнем, поэтому
    // нет наложенных сверху пластин или пятен, висящих над наклонным сколом.
    private static void Rock(Shape p,Vector3 at,float radius,float height,string item,int seed)
    {
        bool copper=item=="copper_ore",iron=item=="iron_ore";
        var matrix=new Color(copper?"775748":iron?"46404b":"778591").Darkened(.084f*Mathf.Abs(Noise(seed)));
        var vein=new Color(copper?"be6a2f":"994329");
        var oxide=new Color(copper?"3d927b":"b5683c");
        int count=copper?5:iron?6:7;
        float narrow=iron?.64f:.82f;
        var axis=Radial(seed*.267f);
        var drift=axis*radius*(copper?.47f:.24f);
        var baseRing=Ring(at-Up*.007f,radius,narrow*radius,count,seed,.23f);
        var shoulder=Ring(at+Up*height*.76f+drift,radius*.92f,radius*narrow*.91f,count,seed,.23f,height*.19f);
        var peak=at+drift*1.12f+Up*height;
        var top=Ring(peak,radius*.54f,radius*narrow*.6f,count,seed+1,.32f,height*.089f);
        if(copper||iron)
        {
            var low=new Vector3[count];
            var high=new Vector3[count];
            for(int i=0;i<count;i++)
            {
                float start=.4f+.29f*Noise(i*5+seed);
                float thickness=Mathf.Min(.968f-start,.092f+.122f*(1+Noise(seed+3*i)));
                low[i]=baseRing[i].Lerp(shoulder[i],start);
                high[i]=baseRing[i].Lerp(shoulder[i],start+thickness);
            }
            p.Band(baseRing,low,at+Up*height*.14f,matrix.Darkened(.19f));
            for(int i=0;i<count;i++)
            {
                int j=(i+1)%count;
                var outward=low[i].Lerp(low[j],.5f)-at-drift*.5f;
                outward.Y=0;
                var tint=(seed+i)%4==0?oxide:vein;
                p.Face(low[i],high[i],low[j],tint.Darkened(.13f),outward);
                p.Face(low[j],high[i],high[j],tint,outward);
            }
            p.Band(high,shoulder,at+Up*height*.61f,matrix);
        }
        else p.Band(baseRing,shoulder,at+Up*height*.4f,matrix,.19f);
        p.Band(shoulder,top,at+Up*height*.73f+drift,matrix.Lightened(.11f),.15f);
        p.Cap(top,peak+Up*height*.038f,matrix.Lightened(.178f),Up);
        if(height<.048f)return;
        // Кромка выветривания и сростки минералов на срезе. Центры лежат
        // внутри грани, нижнее сечение уходит в породу.
        if(iron || copper)
        {
            for(int i=0;i<4;i++)
            {
                var location=peak.Lerp(top[(seed+i)%count],.54f);
                var tone=i%3==0?vein:oxide;
                float size=radius*(.21f+Noise(seed+12+i)*.092f);
                var lower=Ring(location-Up*height*.142f,size,size*.8f,5,seed+i);
                var cap=location+Up*size*(copper?.91f:.52f)+axis*size*.31f;
                var upper=Ring(cap,size*.82f,size*.53f,5,seed+i,.19f,.011f);
                p.Band(lower,upper,location,tone,.22f);
                p.Cap(upper,cap+Up*size*.16f,tone.Lightened(.165f),Up);
            }
        }
    }

    private static void Quarry(Shape p,string item,int state,int variant)
    {
        bool spent=state==0;
        bool thin=state==1;
        float mass=spent?.06f:thin?.59f:1;
        var soil=new Color(item switch {"iron_ore"=>"8b6555","copper_ore"=>"ab7957",_=>"968671"});
        p.Patch(Vector3.Zero,.424f,.412f,soil,variant+3);
        p.Patch(Up*.001f,.372f,.35f,soil.Darkened(.115f),variant+1);
        float angle=variant*1.49f+.32f;
        var back=Radial(angle);
        var side=back.Cross(Up);
        float rise=item=="stone"?.33f:item=="iron_ore"?.39f:.436f;
        Rock(p,back*.144f,.249f,rise*mass,item,17+variant);
        if(!thin)Rock(p,-back*.137f-side*.172f,.195f,rise*.71f*mass,item,3+variant);
        Rock(p,side*.212f-back*.12f,.15f,rise*.51f*mass,item,12+variant);
        p.Detail=true;
        for(int i=0;i<11;i++)
        {
            int seed=variant*17+i;
            float size=.045f+Noise(seed+3)*.024f;
            var at=Radial(angle+i*2.39f)*(.372f+.044f*Noise(seed));
            var color=(i%3!=0 || spent)?new Color("817a71"):item switch
            {
                "iron_ore"=>new("b35830"),"copper_ore"=>new("419481"),_=>new("aba699")
            };
            Pebble(p,at,size,color,seed);
        }
        p.Detail=false;
    }

    private static void Pebble(Shape p,Vector3 at,float size,Color color,int seed)
    {
        var rim=Ring(at,size,size*.84f,6,seed,.25f);
        p.Cap(rim,at+Up*size*.85f+Radial(seed)*size*.3f,color,Up);
    }

    private static void Sand(Shape p,int state,int variant)
    {
        const int pitch=16;
        float amount=state==2?1:state==1?.51f:.09f;
        var sun=new Color("eabf77");
        var clay=new Color("bc844c");
        float Mound(float x,float z,float radius) =>
            Mathf.Max(0,radius-Mathf.Sqrt(x*x+z*z+.0015f));
        // Пологая задняя насыпь и два ближних конуса. Со стороны выемки
        // ковша откос круче. Открытая площадка сохраняет следы пары колёс.
        float Surface(float u,float v)
        {
            float dune=Mound(u+.089f,v+.131f,.37f);
            float small=Mound(u-.247f,v-.049f,.229f);
            float near=Mound(u+.275f,v-.152f,.171f);
            float cut=Mathf.Max(0,.121f-v+.066f*u)*2.1f;
            float edge=Mathf.Lerp(Mathf.Sqrt(u*u+v*v),Mathf.Max(Mathf.Abs(u),Mathf.Abs(v)),.36f)
                +.019f*Mathf.Sin(variant+u*13.7f+v*9.2f);
            float depression=Mathf.Exp(-540*(v-.304f)*(v-.304f))+Mathf.Exp(-540*(v-.41f)*(v-.41f));
            float h=Mathf.Max(Mathf.Min(dune,cut),Mathf.Max(small,near))*(.92f+variant*.05f)*amount;
            return (.032f+h-.016f*depression)*Mathf.Clamp((.503f-edge)*14,0,1)-.017f;
        }
        float turn=variant*Mathf.Pi*.5f;
        const float delta=.5f/pitch;
        for(int z=0;z<=pitch;z++)
        for(int x=0;x<=pitch;x++)
        {
            float u=(float)x/pitch-.5f,v=(float)z/pitch-.5f;
            float height=Surface(u,v)+.0025f*Noise(variant+x+z*13);
            var position=new Vector3(u,height,v).Rotated(Up,turn);
            var normal=new Vector3(Surface(u-delta,v)-Surface(u+delta,v),2*delta,
                Surface(u,v-delta)-Surface(u,v+delta)).Normalized().Rotated(Up,turn);
            var sand=clay.Lerp(sun,Mathf.Clamp(.428f+height*1.72f+Noise(x+z+3)*.068f,.06f,1));
            if(height<.014f)sand=sand.Lerp(clay,Mathf.Clamp((.014f-height)*33,0,1));
            if(v>=.24f && x>=4 && x<=13 && z is 13 or 15)sand=sand.Darkened(.124f);
            int k=p.Vertex(position,normal,sand);
            if(x==0||z==0)continue;
            int prev=k-pitch-1;
            p.Connect(prev-1,prev,k);
            p.Connect(prev-1,k,k-1);
        }
        p.Detail=true;
        for(int i=0;i<12;i++)
        {
            var edge=Radial(i*2.4f+variant)*.433f;
            edge.Y=Surface(edge.X,edge.Z)-.006f;
            Pebble(p,edge.Rotated(Up,turn),.023f+.012f*Noise(i+3),i%3==0?clay:sun,i+variant);
        }
    }
}
