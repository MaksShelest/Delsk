using Simulation.Core;

sealed partial class Study
{
    // Уровень здания задан в фикстуре. Технологический опыт зарабатывается
    // настоящими сериями. Делаем отдельный срез ДО коммерческой партии.
    void LateDairy()
    {
        Cart(1);
        Import("box", 5);
        Import("milk", 23 * 6);
        Produce("make_cheese", 23);
        Mark("xp");
        string id = name == "Lcurd" ? "make_curd" : "make_cream";
        Gather("milk", id == "make_curd" ? 6 : 5, Plant.InputId);
        Produce(id, 1);
        Display(id == "make_curd" ? "curd" : "cream", 7, id == "make_curd" ? 370 : 330);
        Until(3500);
    }

    void Pastry()
    {
        Cart(1);
        Import("grain", 27 * 14);
        Produce("mill_flour", 27);
        Import("box", 4);
        if (name == "P3")
        {
            Cart(2);
            Import("grain", 6 * 14);
            Produce("mill_flour", 6);
        }
        Mark("xp");
        if (name == "P3")
        {
            Gather("beet", 30, Plant.InputId);
            Produce("make_sugar", 1);
            Display("sugar", 6, 67);
            Cart(4);
            Gather("grain", 14, Plant.InputId);
            Produce("mill_flour", 1);
            Display("flour", 3, 150);
            Cart(3);
            // Сначала доставить в закрытую лавку. Население конкурирует
            // за молоко на тех же условиях, что и предприниматель.
            Gather("milk", 1, Shop.InputId);
            List("milk", 215);
            Cart(1);
            Buy(3, "milk", 1);
            Buy(4, "flour", 3);
            Buy(2, "sugar", 6);
        }
        else if (name == "Pimport")
        {
            Import("flour", 3);
            Import("sugar", 6);
            Import("milk", 1);
        }
        else
        {
            Gather("beet", 30, Plant.InputId);
            Produce("make_sugar", 1);
            if (name == "P1")
            {
                Export(Plant.OutputId, "sugar", 6, T + 300);
                if (Units(Bag, "sugar") == 0) Export(Plant.OutputId, "flour", 3, T + 300);
                Until(5000);
                return;
            }
            Carry(Plant.OutputId, Plant.InputId, "sugar", 6);
            Carry(Plant.OutputId, Plant.InputId, "flour", 3);
            Gather("milk", 1, Plant.InputId);
        }
        Produce("bake_milk", 1);
        Display("pastry", 76, 68);
        Until(5000);
    }

    void Metals()
    {
        Cart(3);
        Gather("coal", 10, Plant.InputId);
        Produce("make_coke", 1);
        Display("coke", 5, name == "Mshare" ? 704 : 137);
        Cart(2);
        Buy(3, "coke", 5);
        Gather("iron_ore", 12, Plant.InputId);
        Produce("smelt_steel", 1);
        Display("steel", 10, name == "Mshare" ? 1495 : 472);
    }

    void Furniture()
    {
        Cart(1);
        Gather("wood", 84, Plant.InputId);
        Produce("saw_planks", 6);
        Mark("xp");
        Metals();
        Cart(1);
        if (name == "F1") Export(Plant.OutputId, "plank", 18, T + 400);
        else
        {
            Buy(2, "steel", 2);
            Carry(Plant.OutputId, Plant.InputId, "plank", 18);
            Produce("assemble_furniture", 2);
            Display("furniture", 4, 3200);
        }
        Until(4500);
    }

    void Motor()
    {
        Metals();
        Import("copper_ore", 5 * 22);
        Produce("smelt_copper", 5);
        Mark("xp");
        Carry(Plant.OutputId, Plant.InputId, "copper", 6);
        Produce("draw_wire", 1);
        Display("wire", 4, 1320);
        Cart(1);
        Buy(2, "steel", 10);
        Buy(2, "wire", 4);
        Produce("assemble_motor", 2);
        Mark("motor");
        Export(Plant.OutputId, "motor", 4, name == "Mshare" ? 1500 : 4900);
        Until(name == "Mshare" ? 1500 : 5000);
    }
}
