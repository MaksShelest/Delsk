namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private sealed class GoodsOffer(Shelf shelf,long units,int index)
    {
        internal readonly Shelf Shelf=shelf;
        internal long Left=units;
        internal readonly int Index=index;
        internal int Portions=>LivingCityRules.Goods[Index].Portions;
        internal int Group=>LivingCityRules.Goods[Index].Category;
    }

    // При нехватке на хлеб разрешено взять остаток от выпечки и молочных.
    // Долгосрочный счёт не используется, резерв доступен при редких покупках.
    private static long AvailableFor(CommunityData t,int k)=>k switch
    {
        0=>t.Wallet[0]+t.Wallet[1]+t.Wallet[2],
        >=3=>t.Wallet[k]+t.Living!.Reserve,
        _=>t.Wallet[k]
    };

    private void ShopForHouseholds(CommunityData t,CityDemandRules rules)
    {
        var a=t.Living!;
        var goods=LivingCityRules.Goods;
        var offers=new List<GoodsOffer>();
        foreach(var shelf in SortedShelves())
        {
            int i=Array.FindIndex(goods,g=>g.Item==shelf.Item);
            if(i<0||!shelf.Open)continue;
            a.Offered[i]++;
            long units=ListingFor(shelf,0).Units;
            if(units<=0){a.Empty++;continue;}
            a.Stocked[i]++;
            if(shelf.Price>Portion(_items[shelf.Item].BasePriceMinor,rules.PricePercent)){a.PriceRejected++;continue;}
            a.PriceSum[i]+=shelf.Price;
            a.Listed[i]++;
            if(a.Low[i]==0||a.Low[i]>shelf.Price)a.Low[i]=shelf.Price;
            a.High[i]=Math.Max(a.High[i],shelf.Price);
            offers.Add(new(shelf,units,i));
        }
        // Период и потребность адресуют независимую последовательность.
        // Перебор полок стабилен, глобальные генераторы мира не затрагиваются.
        for(int k=0;k<3;k++)Buy(k,t.Demand[k],false);
        for(int k=0;k<3;k++)Buy(k,Portion(t.Demand[k],EconomyRules.Industry!.City!.Substitution),true);
        for(int k=3;k<t.Demand.Length;k++)Buy(k,t.Demand[k],false);
        for(int k=0;k<t.Demand.Length;k++)
            if(t.Demand[k]>0)a.Misses[k*7+Cause(k)]+=t.Demand[k];

        int Cause(int k)
        {
            var items=goods.Where(x=>x.Category==k).Select(x=>x.Item).ToHashSet(StringComparer.Ordinal);
            if(items.Count==0)return 4;
            if(offers.Any(x=>x.Group==k&&x.Left>0))return 3;
            var shelves=_shelves.Values.Where(x=>items.Contains(x.Item)).ToArray();
            if(shelves.Any(x=>x.Open&&ListingFor(x,0).Units>0))return 2;
            if(shelves.Any(x=>x.Open))return 1;
            if(shelves.Length>0)return 5;
            if(!_enterprises.Values.Any(x=>items.Contains(x.Recipe.OutputItem)) &&
               !_config.ResourceNodes.Any(x=>items.Contains(x.ItemId)))return 6;
            return 0;
        }
        void Buy(int k,long need,bool alternative)
        {
            if(need<=0)return;
            var random=new DeterministicRandom(unchecked(_config.Seed^((ulong)Tick*0x9E3779B97F4A7C15UL)
                ^(0xB45E7000UL+(uint)k+(alternative?16UL:0))));
            long batch=(need+31)/32;
            while(need>0)
            {
                // Сначала выбираем подходящий продукт по цене покрытой порции.
                // Случайный выбор относится только к продавцам одного товара.
                var choices=offers.Where(x=>x.Left>0&&x.Shelf.Price<=(alternative?t.Wallet[k]:AvailableFor(t,k))&&
                    (alternative?x.Group<3&&x.Group!=k:x.Group==k)).ToArray();
                if(choices.Length==0)break;
                var first=choices.OrderBy(x=>x.Shelf.Price*12/Math.Min(x.Portions,need)).ThenBy(x=>x.Index).First();
                var same=choices.Where(x=>x.Index==first.Index).ToArray();
                var prices=same.Select(x=>x.Shelf.Price).ToArray();
                var seller=same.Length==1?first:same[SellerChoice.Draw(prices,random.Next())];
                long price=seller.Shelf.Price;
                long units=Math.Min(Math.Min(seller.Left,(alternative?t.Wallet[k]:AvailableFor(t,k))/price),(need+seller.Portions-1)/seller.Portions);
                if(same.Length>1)units=Math.Min(units,batch);
                long count=Math.Min(need,units*seller.Portions);
                PayForGoods(t,seller,k,units,count,alternative);
                long min=first.Shelf.Price;
                if(same.Length==1)a.Sole+=units;
                else
                {
                    a.Contested+=units;
                    a.Sellers+=units*same.Length;
                    a.Premium+=(price-min)*units;
                    if(price==min)a.Cheapest+=units;
                    if(prices.Count(x=>x==min)>1)a.Tied+=units;
                    if(price==min&&seller.Left==0&&need>count)a.SoldOut++;
                    if(same.Length==2)
                    {
                        int band=PremiumBand(min,prices.Max());
                        a.Pairs[band]+=units;
                        if(price>min)a.Dear[band]+=units;
                    }
                }
                need-=count;
            }
        }
    }

    private static int PremiumBand(long min,long high)
    {
        ReadOnlySpan<int> limits=[0,3,5,10,15,20,30,50,100];
        for(int i=0;i<limits.Length;i++)
            if((Int128)(high-min)*100<=(Int128)min*limits[i])return i;
        return limits.Length;
    }

    private void PayForGoods(CommunityData t,GoodsOffer offer,int k,long units,long covered,bool alternative)
    {
        var a=t.Living!;
        var shelf=offer.Shelf;
        var shop=_buildings[shelf.Shop];
        long amount=checked(units*shelf.Price);
        var tx=_economy.Begin(Tick);
        tx.RemoveFreeStock(shop.Input,shelf.Item,units);
        tx.Pay(_wages,_actors[shop.Owner].Account,amount,"ResidentPurchase",BasketHold);
        tx.Commit();
        long reserve=Math.Max(0,amount-t.Wallet[k]);
        t.Wallet[k]-=amount-reserve;
        if(k==0)
        {
            long dessert=Math.Min(t.Wallet[2],reserve);
            t.Wallet[2]-=dessert;
            t.Wallet[1]-=reserve-dessert;
        }
        else
        {
            a.Reserve-=reserve;
            a.FromReserve+=reserve;
        }
        t.Spend[k]+=amount;
        t.Demand[k]-=covered;
        a.Covered[k]+=covered;
        if(alternative)a.Substituted[k]+=covered;
        offer.Left-=units;
        a.Units[offer.Index]+=units;
        a.Purchases[offer.Index]++;
        a.Cost[offer.Index]+=amount;
        a.Portions[offer.Index]+=covered;
        a.ExtraPortions+=covered-units;
        _flows[shelf.Item].FinalUse+=units;
        var old=_basket!;
        _basket=old with {Paid=old.Paid+amount,ResidentConsumed=old.ResidentConsumed+units,Unmet=old.Unmet-covered};
        Emit("ResidentPurchase",shop.Owner,shelf.Shop,shelf.Item,units,amount,reason:alternative?"Substitution":"Stall");
        ShelfSale(shelf,units,amount);
    }
}
