using Godot;

// Объекты помещаются в одну клетку. Состояние залежи меняет число видимых фрагментов.
public static partial class WorldModels
{
    private static MeshInstance3D Facet(Node3D root,Mesh mesh,Color color,Vector3 position)
    {
        var node=new MeshInstance3D {Mesh=mesh,Position=position,MaterialOverride=new StandardMaterial3D{
            AlbedoColor=color,Roughness=.9f}};
        root.AddChild(node);
        return node;
    }
    private static MeshInstance3D Beam(Node3D root,Vector3 at,Vector3 size,string tint)=>
        Facet(root,new BoxMesh{Size=size},new(tint),at);
    private static MeshInstance3D Drum(Node3D root,Vector3 at,float r,float h,string tint,float? top=null,int sides=12)=>
        Facet(root,new CylinderMesh{BottomRadius=r,TopRadius=top??r,Height=h,RadialSegments=sides,Rings=1},new(tint),at);

    public static Node3D IndustrialBuilding(string type,int level)
    {
        var root=new Node3D{Name=type};
        bool oil=type=="chemical";
        string blue=oil?"177e82":"405ca6", gold="f7ad38", slate="303f56", ice="8ce0ed";
        Beam(root,new(0,.04f,0),new(.96f,.08f,.96f),"727e81");
        Beam(root,new(0,.09f,0),new(.91f,.04f,.91f),"ddd6b9");
        Beam(root,new(.01f,.31f,.12f),new(.83f,.4f,.55f),"f9e6bf");
        Beam(root,new(.01f,.14f,.12f),new(.85f,.08f,.57f),blue);
        Beam(root,new(.01f,.5f,.12f),new(.9f,.09f,.62f),blue);
        Beam(root,new(.01f,.555f,.12f),new(.84f,.035f,.57f),slate);
        Beam(root,new(.23f,.27f,.409f),new(.24f,.32f,.024f),slate);
        for(int i=0;i<5;i++)Beam(root,new(.23f,.16f+.048f*i,.425f),new(.2f,.033f,.02f),"7c9aad");
        Beam(root,new(.23f,.456f,.41f),new(.31f,.035f,.12f),gold);
        for(int i=0;i<3;i++)
        {
            float x=i*.135f-.29f;
            Beam(root,new(x,.335f,.403f),new(.114f,.16f,.021f),slate);
            Beam(root,new(x,.34f,.417f),new(.089f,.122f,.012f),ice);
            Beam(root,new(.429f,.33f,.281f-i*.154f),new(.017f,.13f,.106f),slate);
        }
        if(oil)
        {
            for(int i=0;i<3;i++)
            {
                float x=-.29f+i*.29f,h=.65f+((i+1)%3)*.17f;
                Drum(root,new(x,h/2+.1f,-.265f),.13f,h,"e4ecdf");
                Drum(root,new(x,h+.14f,-.265f),.134f,.08f,blue,.085f);
                Drum(root,new(x,h+.205f,-.265f),.045f,.06f,slate);
                for(int j=0;j<2;j++)Drum(root,new(x,h-.16f*j,-.265f),.136f,.06f,j==0?gold:blue);
            }
            foreach(float x in new[]{-.29f,.08f}){
                Drum(root,new(x,.69f,.12f),.04f,.23f,gold);
                Drum(root,new(x,.573f,.12f),.066f,.024f,"ecd49f");
            }
            Drum(root,new(-.105f,.8f,.12f),.04f,.45f,gold).RotateZ(Mathf.Pi/2);
            Drum(root,new(.29f,.66f,.195f),.1f,.19f,"bac7c5");
            Drum(root,new(.29f,.765f,.195f),.095f,.04f,blue);
        }
        else
        {
            Beam(root,new(0,.385f,-.233f),new(.75f,.55f,.34f),"d3d8f0");
            Beam(root,new(0,.69f,-.233f),new(.8f,.09f,.42f),blue);
            Beam(root,new(0,.74f,-.233f),new(.58f,.02f,.36f),slate);
            Beam(root,new(-.065f,.767f,.12f),new(.397f,.398f,.08f),"118370");
            Beam(root,new(-.065f,.77f,.168f),new(.255f,.242f,.03f),slate);
            Beam(root,new(-.065f,.77f,.188f),new(.142f,.14f,.024f),ice);
            foreach(float k in new[]{-.08f,0,.08f})foreach(int sign in new[]{-1,1})
            {
                Beam(root,new(-.065f+.17f*sign,.77f+k,.174f),new(.092f,.029f,.025f),gold);
                Beam(root,new(-.065f+k,.77f+.17f*sign,.174f),new(.029f,.09f,.025f),gold);
            }
            Drum(root,new(.29f,.84f,-.21f),.016f,.42f,slate);
            Drum(root,new(.29f,1.05f,-.21f),.045f,.06f,"fa614e");
        }
        for(int i=0;i<level;i++)Beam(root,new(-.33f+i*.073f,.49f,.437f),new(.042f,.04f,.017f),gold);
        return root;
    }

    public static Node3D Deposit(string item,long stock,long capacity)
    {
        var root=new Node3D{Name=item};
        Drum(root,new(0,.024f,0),.455f,.045f,item=="bauxite"?"b26945":"907863",.421f,9);
        if(stock<=0)return root;
        int n=stock*2<capacity?3:7;
        if(item=="oil")
        {
            Drum(root,new(0,.054f,0),.34f,.022f,"252d47",.33f,9);
            foreach(float x in new[]{-.17f,.17f}){
                Beam(root,new(x,.29f,-.02f),new(.055f,.53f,.055f),"675036").RotateZ(x*1.52f);
                Beam(root,new(x,.078f,-.02f),new(.14f,.057f,.12f),"c0a463");
            }
            Beam(root,new(0,.55f,0),new(.68f,.08f,.095f),"f49934").RotateZ(.22f);
            Beam(root,new(.312f,.61f,0),new(.12f,.215f,.11f),"38536b").RotateZ(.28f);
            Drum(root,new(.3f,.325f,0),.015f,.51f,"d5e0dc");
        }
        else for(int i=0;i<n;i++)
        {
            float x=i==0?0:Mathf.Sin(i*1.047f)*.225f,z=i==0?0:Mathf.Cos(i*1.047f)*.225f;
            if(item=="quartz")
            {
                float h=.22f+(i%3)*.091f+(i==0?.23f:0);
                var cluster=new Node3D{Position=new(x,.042f,z),Rotation=new(z*1.45f,0,-x*1.45f)};
                root.AddChild(cluster);
                Drum(cluster,new(0,h/2,0),.088f,h,i%2==0?"87c4d7":"b4d7ec",.082f,6);
                Drum(cluster,new(0,h+.075f,0),.083f,.15f,"f6fbfb",.001f,6);
            }
            else if(item=="coal")
            {
                Beam(root,new(x,i==0?.21f:.128f,z),new(.196f,.19f,.21f),i%2==0?"243042":"445061").Rotation=new(.25f,i,.27f);
            }
            else
            {
                Drum(root,new(x,.11f,z),.149f,.157f,"ac4935",.124f,6);
                Drum(root,new(x,.202f,z),.127f,.054f,"ffd185",.118f,6);
                Drum(root,new(x,.257f,z),.12f,.067f,"d36839",.089f,6);
            }
        }
        return root;
    }
}
