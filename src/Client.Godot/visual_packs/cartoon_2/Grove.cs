using Godot;

internal sealed partial class Countryside
{
    private static readonly Color[] Foliage =
    [
        new("518346"),new("76a344"),new("42825b"),new("5e9445"),new("95af47")
    ];

    // Невысокие пучки на опушках, обочинах и пастбищах. У листа есть ребро и светлый кончик.
    private static void Tuft(Shape p,Vector3 at,float h,int seed,bool flower=false)
    {
        Color stem=new("46743c"),leaf=new(seed%2==0?"87b040":"9db64d");
        for(int i=0;i<5;i++)
        {
            var axis=Radial(seed+i*2.4f);
            var side=axis.Cross(Up)*(.16f*h);
            var middle=at+(axis*.31f+Up*.44f)*h;
            var tip=at+(axis*(.66f+.18f*Noise(i))+Up*(.72f+.29f*Noise(seed+i)))*h;
            int k=p.Vertex(at,Up,stem);
            p.Vertex(middle+side,Up,leaf);
            p.Vertex(tip,Up,leaf.Lightened(.11f));
            p.Vertex(middle-side,Up,leaf);
            p.Connect(k,k+1,k+3);
            p.Connect(k+1,k+2,k+3);
        }
        if(!flower)return;
        var center=at+Up*h*1.14f;
        p.Limb(at,center,h*.038f,h*.025f,stem,3);
        var tint=new Color((seed%3) switch {0=>"fff6da",1=>"ffa534",_=>"dd6461"});
        for(int i=0;i<5;i++)
        {
            var dir=Radial(seed+i*Mathf.Tau/5);
            var half=dir.Cross(Up)*h*.15f;
            var edge=center+(dir*.24f+Up*.12f)*h;
            p.Quad(center,edge-half,edge+dir*h*.125f,edge+half,tint,Up);
        }
        p.Cap(Ring(center+Up*h*.092f,h*.15f,h*.15f,5,seed),center+Up*h*.2f,new("e2ad33"),Up);
    }

    // Крона состоит из асимметричных лопастей. У каждой разные контуры нижней
    // кромки, плеч и вершины, с освещёнными верхушками и затенённым подлеском.
    private static void Crown(Shape p,Vector3 at,float width,float height,Color leaf,int seed,int sides=8)
    {
        float depth=width*(.94f+.12f*Noise(seed));
        var bias=Radial(seed)*width*.19f;
        var baseRing=Ring(at-Up*height*.46f,width*.8f,depth*.72f,sides,seed,.19f,height*.12f);
        var rim=Ring(at+Up*height*.03f,width,depth,sides,seed+1,.16f,height*.14f);
        var shoulder=Ring(at+Up*height*.68f+bias,width*.59f,depth*.59f,sides,seed+2,.28f,height*.16f);
        var light=leaf.Lerp(new("b8c950"),.23f);
        p.Cap(baseRing,at-Up*height*.72f,leaf.Darkened(.22f),Vector3.Down);
        p.Band(baseRing,rim,at,leaf.Darkened(.08f),.09f);
        p.Band(rim,shoulder,at,leaf,.08f);
        p.Cap(shoulder,at+bias+Up*height,light,Up);
    }

    private static void Spruce(Shape p,Vector3 root,float size,int seed)
    {
        var lean=Radial(seed)*size*.026f;
        p.Limb(root,root+Up*size*.72f+lean,size*.039f,size*.012f,Bark,6);
        for(int i=0;i<4;i++)
        {
            var knot=root+Up*size*.211f;
            p.Limb(knot,knot+(Radial(seed+i*1.57f)*.139f+Up*.067f)*size,.016f*size,.008f*size,Bark);
            float t=i*.21f;
            var center=root+Up*size*(.25f+t*.77f)+lean*(t+.25f);
            float r=(.225f-.034f*i)*size;
            var skirt=Ring(center,r,r,12,seed+2*i,.115f,.028f*size);
            var shoulder=Ring(center+Up*.103f*size,r*.64f,r*.64f,12,seed+2*i,.14f,.02f*size);
            for(int j=0;j<12;j+=2)skirt[j]=center+(skirt[j]-center)*.78f+Up*.058f*size;
            var green=new Color(seed%2==0?"24634f":"346d55").Lerp(new("85b34e"),t*.91f);
            p.Cap(skirt,center+Up*size*.066f,green.Darkened(.32f),Vector3.Down);
            p.Band(skirt,shoulder,center,green,.14f);
            p.Cap(shoulder,center+Up*size*.334f+lean,green.Lightened(.035f),Up);
        }
    }

    private static void Tree(Shape p,Vector3 root,float size,int seed,int species)
    {
        if(species==0){Spruce(p,root,size,seed);return;}
        bool pale=species==2;
        float width=pale?.148f:.203f;
        float height=pale?.30f:.184f;
        var bark=pale?new Color("d7cba8"):Bark;
        var leaf=Foliage[pale?1+seed%2*3:seed%4];
        var lean=Radial(seed)*size*.06f;
        var elbow=root+Up*size*.23f-lean*.4f;
        var fork=elbow+Up*size*.19f+lean;
        var tip=fork+Up*size*(pale?.27f:.32f)+lean*.55f;
        p.Limb(root,elbow+Up*size*.017f,size*.065f,size*.04f,bark,7);
        p.Limb(elbow,fork+Up*.019f*size,size*.039f,size*.032f,bark,6);
        p.Limb(fork,tip,size*.032f,size*.012f,bark,6);
        for(int i=0;i<3;i++)
        {
            var axis=Radial(seed*.77f+i*2.17f);
            float offset=.088f+i*.038f;
            var branch=fork+(axis*(pale?.101f:.17f)+Up*offset)*size;
            var bend=fork+(axis*(pale?.067f:.102f)+Up*offset*.07f)*size;
            p.Limb(fork-Up*size*.071f,bend,size*.027f,size*.016f,bark);
            p.Limb(bend,branch,size*.017f,size*.009f,bark);
            Crown(p,branch+Up*size*.068f,width*size*.81f,height*size*.71f,
                leaf.Lerp(Foliage[(seed+i)%4],.34f),seed+i+1,7);
        }
        Crown(p,tip,width*size,height*size,leaf,seed,10);
        if(!pale)Crown(p,tip-lean+Up*size*.07f,width*size*.76f,height*size*.81f,
            leaf.Lerp(Foliage[1],.24f),seed+11);
        p.Detail=true;
        for(int i=0;i<3;i++)
        {
            var axis=Radial(seed+i*2.09f);
            p.Limb(root+Up*size*.104f,root+axis*size*.112f,size*.037f,size*.012f,bark);
            if(pale)
            {
                var scar=root.Lerp(elbow,.24f+i*.265f);
                p.Limb(scar,scar+Up*.015f*size,size*(.062f-.006f*i),size*(.06f-.006f*i),Bark,7);
            }
        }
        p.Detail=false;
    }

    private static void Stump(Shape p,Vector3 foot,float size,int seed)
    {
        var cut=foot+Up*size*.127f;
        p.Limb(foot,cut,size*.093f,size*.064f,Bark,8,true);
        p.Cap(Ring(cut+Up*.001f,.055f*size,.055f*size,8,seed,.055f),cut+Up*.002f,new("e5ad69"),Up);
        p.Detail=true;
        p.Patch(cut+Up*.003f,size*.025f,size*.024f,new("b67346"),seed+3);
        var axis=Radial(seed);
        p.Limb(foot+axis*.026f+Up*.049f,foot+axis*.107f+Up*.127f,.026f,.014f,Bark,5,true);
        var shard=foot-axis*.145f+Up*.026f;
        var side=axis.Cross(Up);
        p.Limb(shard-side*.1f,shard+side*.126f,.019f,.009f,Bark,5,true);
        p.Limb(shard,shard-axis*.075f+side*.056f,.011f,.006f,Bark);
        p.Detail=false;
    }

    private static void Grove(Shape p,int state,int variant)
    {
        bool thin=state%2!=0;
        bool cut=state<2;
        for(int i=0;i<(thin?2:3);i++)
        {
            int seed=variant*5+i+7;
            float angle=variant*.79f+i*(thin?Mathf.Pi:Mathf.Tau/3);
            var at=Radial(angle)*(.293f+.022f*Noise(seed));
            float size=.91f+.118f*Noise(seed+6);
            p.Patch(at+Up*(.001f*i),.235f,.216f,new(cut?"9b8b59":"668a4a"),seed);
            if(cut)Stump(p,at,size,seed);
            else Tree(p,at,size*(state<4?.53f:1),seed,((variant+i*2)%5) switch {0 or 3=>0,1 or 2=>1,_=>2});
            p.Detail=true;
            for(int j=0;j<3;j++)
                Tuft(p,at+Radial(angle+1.6f*j)*.14f,.071f+.022f*Noise(seed+j),seed+j,i==1 && j==1);
            p.Detail=false;
        }
    }
}
