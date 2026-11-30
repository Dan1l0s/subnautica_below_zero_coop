using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace BelowZeroDive
{
    public sealed partial class SharedStation
    {
        static TechType[] lockerRecipes;
        static void ReadRecipes(CraftNode node,List<TechType> found){
            if(node.action==TreeAction.Craft && CargoStore.Plain(node.techType0.ToString()) &&
                TechData.GetCraftAmount(node.techType0)>0 && TechData.GetCraftAmount(node.techType0)<=16){
                var linked=TechData.GetLinkedItems(node.techType0);
                if(linked==null || linked.Count==0)found.Add(node.techType0);
            }
            for(int i=0;i<node.childCount;i++)ReadRecipes((CraftNode)node[i],found);
        }
        static TechType[] Recipes(){
            if(lockerRecipes!=null)return lockerRecipes;
            var tree=CraftTree.GetTree(CraftTree.Type.Fabricator);
            if(tree==null || tree.nodes==null)return new TechType[0];
            var found=new List<TechType>();
            ReadRecipes(tree.nodes,found);
            return lockerRecipes=found.Distinct().ToArray();
        }
        static string Ingredients(TechType recipe,IEnumerable<ItemView> available){
            var inputs=new List<string>();
            foreach(var cost in TechData.GetIngredients(recipe)){
                var matches=available.Where(i=>ItemData.Type(i.kind)==cost.techType.ToString()).OrderBy(i=>i.id,StringComparer.Ordinal).Take(cost.amount).ToArray();
                if(matches.Length!=cost.amount)return null;
                inputs.AddRange(matches.Select(i=>i.id+"."+i.version));
            }
            return inputs.Count==0?null:string.Join(":",inputs.ToArray());
        }
        void DrawRecipes(string box,Action<string,Action> add){
            if(!view.boxes.Any(b=>b.id==box && b.fabricator))return;
            foreach(var recipe in Recipes()){
                if(!KnownTech.Contains(recipe))continue;
                var inputs=Ingredients(recipe,view.items.Where(i=>i.owner==Box(box)));
                if(inputs==null)continue;
                add("Изготовить из содержимого: "+Language.main.Get(recipe),()=>{
                    string order=CargoStore.Id(view.world+"|"+box+"|"+recipe+"|"+inputs);
                    Request(box,order,0,"craft:"+recipe+":"+inputs);
                });
            }
        }
        static bool CanUseFabricator(Base habitat,StorageContainer bin){
            return habitat.GetComponentsInChildren<Fabricator>().Any(f=>f.isActiveAndEnabled &&
                (f.transform.position-bin.transform.position).sqrMagnitude<=100 && f.GetComponentInParent<Constructable>() &&
                f.GetComponentInParent<Constructable>().constructed && f.logic && f.logic.currentTechType==TechType.None &&
                habitat.IsPowered(f.transform.position));
        }
        Dictionary<string,List<string>> unpaid;
        static string PowerReceipt(string world,string order){return "DiveLink.Power."+world+"."+order;}
        void RestorePowerCharges(Base habitat,string key){
            if(!Ready())return;
            var receipts=Story.StoryGoalManager.main.completedGoals;
            if(unpaid==null)unpaid=store.PowerOrders.Where(entry=>!receipts.Contains(PowerReceipt(store.World,entry.Key)))
                .GroupBy(entry=>entry.Value).ToDictionary(g=>g.Key,g=>g.Select(entry=>entry.Key).ToList());
            List<string> orders;
            if(!unpaid.TryGetValue(key,out orders))return;
            var relay=habitat.GetComponent<PowerRelay>();
            while(orders.Count>0 && relay && relay.GetPower()>=5){
                string receipt=PowerReceipt(store.World,orders[orders.Count-1]);
                if(!receipts.Contains(receipt)){
                    float used;if(!PowerSystem.ConsumeEnergy(relay,5,out used))break;
                    receipts.Add(receipt);
                }
                orders.RemoveAt(orders.Count-1);
            }
            if(orders.Count==0)unpaid.Remove(key);
        }
        bool CraftFromLocker(BoxView box,string order,string spec){
            var fields=spec.Split(new[]{':'},2);TechType recipe;StorageContainer bin;
            if(fields.Length!=2||!Enum.TryParse(fields[0],out recipe)||Array.IndexOf(Recipes(),recipe)<0||
                !KnownTech.Contains(recipe)||!local.TryGetValue(box.id,out bin)||!bin ||
                order!=CargoStore.Id(store.World+"|"+box.id+"|"+recipe+"|"+fields[1]))return false;
            var habitat=bin.GetComponentInParent<Base>();if(!Ready() || !habitat || !CanUseFabricator(habitat,bin))return false;
            string key=Identity(habitat);if(key==null)return false;
            RestorePowerCharges(habitat,key);
            if(unpaid==null || unpaid.ContainsKey(key))return false;
            var owner=Box(box.id);
            var holdings=store.Items.Where(i=>i.Owner==owner).Select(i=>new ItemView{id=i.Id,version=i.Version,kind=i.Kind}).ToArray();
            var inputs=Ingredients(recipe,holdings);int count=TechData.GetCraftAmount(recipe);
            if(inputs!=fields[1]||holdings.Length-inputs.Split(':').Length+count>box.capacity)return false;
            var relay=habitat.GetComponent<PowerRelay>();
            bool powered=GameModeManager.GetOption<bool>(GameOption.TechnologyRequiresPower);
            if(powered && (!relay || relay.GetPower()<5))return false;
            if(!store.Recipe(order,owner,recipe.ToString(),count,inputs,null,powered?key:null))return false;
            if(powered){
                unpaid[key]=new List<string>{order};
                RestorePowerCharges(habitat,key);
            }
            return true;
        }
    }
}
