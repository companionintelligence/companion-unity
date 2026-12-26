using System;
using System.IO;
using Companion.AI.Avatar;
using UnityEngine;

namespace Companion.Avatar
{
    /// <summary>Sample June's Rocketbox start, two stroll cycles, stop and conversation in metres.</summary>
    internal sealed class MuseumWalk
    {
        const float Rate = 30;
        readonly Transform root, head, pelvis;
        readonly Transform[] joints;
        readonly Quaternion[] neutral, rotations;
        readonly Vector3[] path;
        readonly Pose origin;
        readonly Vector3 hip;
        readonly Quaternion headRest;
        readonly GazeController gaze;
        readonly int arrival;
        bool wasTracking;
        int variation;
        Quaternion route;
        public bool Active { get; private set; }
        public float ArrivalTime => arrival / Rate;

        public MuseumWalk(AvatarRig rig, TextAsset motion)
        {
            root = rig.transform;
            head = rig.Head;
            gaze = rig.GetComponent<GazeController>();
            origin = new Pose(root.position,root.rotation);
            headRest = Quaternion.Inverse(root.rotation)*head.rotation;
            using var reader = new BinaryReader(new MemoryStream(motion.bytes,false));
            if (reader.ReadUInt32()!=0x314e554a) throw new InvalidDataException("Expected JUN1 motion.");
            int count=reader.ReadUInt16(), frames=reader.ReadUInt16();
            arrival=reader.ReadUInt16();
            if (count!=52 || frames<=arrival+600) throw new InvalidDataException("Incomplete June tour.");
            joints=new Transform[count];
            neutral=new Quaternion[count];
            path=new Vector3[frames];
            rotations=new Quaternion[count*frames];
            for(int j=0;j<count;j++)
            {
                var name=reader.ReadString();
                joints[j]=AvatarRig.FindBone(rig.AvatarRoot,name);
                if (!joints[j]) throw new InvalidDataException("Missing June bone " + name);
                neutral[j]=joints[j].localRotation;
            }
            pelvis=joints[0];
            hip=pelvis.localPosition;
            // The clip was mirrored into Unity axes when packed. Quaternions use signed 16-bit components.
            for(int i=0;i<frames;i++)
            {
                path[i]=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
                for(int j=0;j<count;j++)
                    rotations[i*count+j]=new Quaternion(reader.ReadInt16()/32767f,reader.ReadInt16()/32767f,
                        reader.ReadInt16()/32767f,reader.ReadInt16()/32767f).normalized;
            }
        }

        public void Begin(int era)
        {
            if (!Active && gaze) { wasTracking=gaze.enabled; gaze.enabled=false; }
            variation=era;
            route=Quaternion.Euler(0,era==3?5.5f:0,0);
            Active=true;
        }

        public Vector3 Position(float time)
        {
            float f=Mathf.Clamp(time*Rate,0,arrival);
            int i=(int)f;
            var p=Vector3.Lerp(path[i],path[i+1],f-i);
            var end=path[arrival];
            return origin.position + route*new Vector3(p.x-end.x, 0, p.z-end.z);
        }

        public void Sample(float time, Vector3 viewer, float settle = 0)
        {
            if (!Active) return;
            float f=Mathf.Clamp(time*Rate,0,arrival);
            int i=(int)f;
            root.SetPositionAndRotation(Position(time), Quaternion.Slerp(route,Quaternion.identity,settle)*origin.rotation);
            pelvis.localPosition=new Vector3(0,Mathf.Lerp(path[i].y,path[i+1].y,f-i),0);
            // Keep the planted feet from the stop. Bring in a different phrase of the talk clip per room.
            float t=Mathf.Max(0,time-ArrivalTime);
            float gesture=variation==0 ? 4.3f : variation==1 ? 10.4f : variation==2 ? 18.9f : 2.3f;
            float g=Mathf.Min(path.Length-2, arrival + (t+gesture)*Rate);
            float blend=Mathf.SmoothStep(0,1,t/.58f);
            for (int j=0;j<joints.Length;j++)
            {
                var q=PoseAt(j,f);
                joints[j].localRotation=blend>0 ? Quaternion.Slerp(q,PoseAt(j,g),blend) : q;
            }
            // Cap the attention turn so a visitor moving to the side never turns the whole body in place.
            Vector3 toward=(viewer-head.position).normalized;
            if(toward.sqrMagnitude>.5f)
            {
                var look=Vector3.RotateTowards(root.forward,toward,.66f,0);
                head.rotation=Quaternion.Slerp(head.rotation,Quaternion.LookRotation(look)*headRest,.62f);
            }
            if(settle>0)
            {
                pelvis.localPosition=Vector3.Lerp(pelvis.localPosition,hip,settle);
                for(int j=0;j<joints.Length;j++)
                    joints[j].localRotation=Quaternion.Slerp(joints[j].localRotation,neutral[j],settle);
            }
        }

        Quaternion PoseAt(int joint,float frame)
        {
            int key=(int)frame;
            int index=key*joints.Length+joint;
            return Quaternion.Slerp(rotations[index],rotations[index+joints.Length],frame-key);
        }

        public void End()
        {
            if (!Active) return;
            Active=false;
            if (!root) return;
            root.SetPositionAndRotation(origin.position,origin.rotation);
            pelvis.localPosition=hip;
            for (int i=0;i<joints.Length;i++) joints[i].localRotation=neutral[i];
            if(gaze) gaze.enabled=wasTracking;
        }
    }
}
