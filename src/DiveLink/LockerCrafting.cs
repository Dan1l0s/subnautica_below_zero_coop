using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class SharedStation
    {
        // Material recipes whose native outputs have no additional equipment state.
        static readonly TechType[] lockerRecipes={TechType.Glass,TechType.CopperWire,TechType.TitaniumIngot,TechType.WiringKit,TechType.PlasteelIngot,TechType.EnameledGlass};
        static string Ingredients(TechType recipe,IEnumerable<ItemView> available){
            var inputs=new List<string>();
            foreach(var cost in TechData.GetIngredients(recipe)){
                var matches=available.Where(i=>i.kind==cost.techType.ToString()).OrderBy(i=>i.id,StringComparer.Ordinal).Take(cost.amount).ToArray();
                if(matches.Length!=cost.amount)return null;
                inputs.AddRange(matches.Select(i=>i.id+"."+i.version));
            }
            return inputs.Count==0?null:string.Join(":",inputs.ToArray());
        }
        void DrawRecipes(string box){
            if(!view.boxes.Any(b=>b.id==box && b.fabricator))return;
            foreach(var recipe in lockerRecipes){
                if(!KnownTech.Contains(recipe))continue;
                var inputs=Ingredients(recipe,view.items.Where(i=>i.owner==Box(box)));
                if(inputs==null)continue;
                if(GUILayout.Button("Изготовить из содержимого: "+Language.main.Get(recipe))){
                    string order=CargoStore.Id(view.world+"|"+box+"|"+recipe+"|"+inputs);
                    Request(box,order,0,"craft:"+recipe+":"+inputs);
                }
            }
        }
        static bool CanUseFabricator(Base habitat,StorageContainer bin){
            return habitat.GetComponentsInChildren<Fabricator>().Any(f=>f.isActiveAndEnabled &&
                (f.transform.position-bin.transform.position).sqrMagnitude<=100 && f.GetComponentInParent<Constructable>() &&
                f.GetComponentInParent<Constructable>().constructed && f.logic && f.logic.currentTechType==TechType.None &&
                habitat.IsPowered(f.transform.position));
        }
        bool CraftFromLocker(BoxView box,string order,string spec){
            var fields=spec.Split(new[]{':'},2);TechType recipe;StorageContainer bin;
            if(fields.Length!=2||!Enum.TryParse(fields[0],out recipe)||Array.IndexOf(lockerRecipes,recipe)<0||
                !KnownTech.Contains(recipe)||!local.TryGetValue(box.id,out bin)||!bin ||
                order!=CargoStore.Id(store.World+"|"+box.id+"|"+recipe+"|"+fields[1]))return false;
            var habitat=bin.GetComponentInParent<Base>();if(!habitat || !CanUseFabricator(habitat,bin))return false;
            var owner=Box(box.id);
            var holdings=store.Items.Where(i=>i.Owner==owner).Select(i=>new ItemView{id=i.Id,version=i.Version,kind=i.Kind}).ToArray();
            var inputs=Ingredients(recipe,holdings);int count=TechData.GetCraftAmount(recipe);
            if(inputs!=fields[1]||holdings.Length-inputs.Split(':').Length+count>box.capacity)return false;
            var relay=habitat.GetComponent<PowerRelay>();
            return store.Recipe(order,owner,recipe.ToString(),count,inputs,()=>relay && CrafterLogic.ConsumeEnergy(relay,5));
        }
    }
}
