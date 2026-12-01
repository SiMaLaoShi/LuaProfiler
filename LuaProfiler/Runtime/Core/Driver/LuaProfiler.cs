/*
               #########                       
              ############                     
              #############                    
             ##  ###########                   
            ###  ###### #####                  
            ### #######   ####                 
           ###  ########## ####                
          ####  ########### ####               
         ####   ###########  #####             
        #####   ### ########   #####           
       #####   ###   ########   ######         
      ######   ###  ###########   ######       
     ######   #### ##############  ######      
    #######  #####################  ######     
    #######  ######################  ######    
   #######  ###### #################  ######   
   #######  ###### ###### #########   ######   
   #######    ##  ######   ######     ######   
   #######        ######    #####     #####    
    ######        #####     #####     ####     
     #####        ####      #####     ###      
      #####       ###        ###      #        
        ###       ###        ###               
         ##       ###        ###               
__________#_______####_______####______________
                我们的未来没有BUG                
* ==============================================================================
* Filename: LuaProfiler
* Created:  2018/7/13 14:29:22
* Author:   エル・プサイ・コングリィ
* Purpose:  
* ==============================================================================
*/

#if UNITY_EDITOR || USE_LUA_PROFILER
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using RefDict = System.Collections.Generic.Dictionary<string, System.Collections.Generic.HashSet<string>>;
using UnityEngine;
#if ENABLE_PROFILER && UNITY_2022_3_OR_NEWER
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using Unity.Profiling.LowLevel.Unsafe;
#endif
#if UNITY_5_5_OR_NEWER
using UnityEngine.Profiling;
#endif

namespace MikuLuaProfiler
{
#if ENABLE_PROFILER && UNITY_2022_3_OR_NEWER
    // A Lua scope can outlive its managed Begin/End entry point.
    [Unity.Profiling.IgnoredByDeepProfiler]
#endif
    public static class LuaProfiler
    {
        #region member
        private static IntPtr _mainL = IntPtr.Zero;
        private static readonly Stack<Sample> beginSampleMemoryStack = new Stack<Sample>();
#if ENABLE_PROFILER && UNITY_2022_3_OR_NEWER
        // Names of instrumented Lua functions repeat; reuse their marker handles.
        private static readonly Dictionary<string, CustomSampler> unitySamplers = new Dictionary<string, CustomSampler>();
        private static unsafe long* luaMemoryCounter;
#endif
        private static int m_currentFrame = 0;
        public static int mainThreadId = -100;
        const long MaxB = 1024;
        const long MaxK = MaxB * 1024;
        const long MaxM = MaxK * 1024;
        const long MaxG = MaxM * 1024;
        
        private const string SERVER_CONFIG_NAME = "/LUAPROFILER_SERVER";

        private static Action<Sample> m_onReceiveSample;
        private static Action<LuaRefInfo> m_onReceiveRef;
        private static Action<LuaDiffInfo> m_onReceiveDiff;
        public static void RegisterOnReceiveSample(Action<Sample> onReceive)
        {
            m_onReceiveSample = onReceive;
        }
        public static void RegisterOnReceiveRefInfo(Action<LuaRefInfo> onReceive)
        {
            m_onReceiveRef = onReceive;
        }
        public static void RegisterOnReceiveDiffInfo(Action<LuaDiffInfo> onReceive)
        {
            m_onReceiveDiff = onReceive;
        }

        public static void UnRegistReceive()
        {
            m_onReceiveSample = null;
            m_onReceiveRef = null;
            m_onReceiveDiff = null;
        }
        #endregion

        #region property
        public static bool m_hasL = false;
        public static IntPtr mainL
        {
            get
            {
                return _mainL;
            }
            set
            {
                if (value != IntPtr.Zero)
                {
                    m_hasL = true;
                }
                else
                {
                    m_hasL = false;
                }
                _mainL = value;
            }
        }
        public static bool IsMainThread
        {
            get
            {
                return System.Threading.Thread.CurrentThread.ManagedThreadId == mainThreadId;
            }
        }
        #endregion

        #region sample
        public static void BeginSampleCSharp(string name)
        {
            BeginSample(_mainL, name, false);
        }
        public static void EndSampleCSharp()
        {
            EndSample(_mainL);
        }

        public static long getcurrentTime
        {
            get
            {
                return System.Diagnostics.Stopwatch.GetTimestamp();
            }
        }

        public static void BeginSample(IntPtr luaState, string name)
        {
            BeginSample(luaState, name, true);
        }

        private static void BeginSample(IntPtr luaState, string name, bool mirrorToUnity)
        {
            if (!IsMainThread)
            {
                return;
            }

            try
            {
                int frameCount = Time.frameCount;
                long memoryCount = LuaLib.GetLuaMemory(luaState);

                if (m_currentFrame != frameCount)
                {
                    m_currentFrame = frameCount;
                    PopAllSampleWhenLateUpdate(luaState);
                }
                Sample sample = Sample.Create(getcurrentTime, (int)memoryCount, name);
                beginSampleMemoryStack.Push(sample);
#if ENABLE_PROFILER && UNITY_2022_3_OR_NEWER
                if (mirrorToUnity && Profiler.enabled && !string.IsNullOrEmpty(name))
                {
                    if (!unitySamplers.TryGetValue(name, out CustomSampler sampler))
                    {
                        sampler = CustomSampler.Create("Lua/" + name);
                        unitySamplers.Add(name, sampler);
                    }
                    sampler.Begin();
                    sample.unityProfilerSampler = sampler;
                }
#endif
            }
            catch(Exception e)
            {
                Debug.LogError(e);
            }
        }

        public static int GetStackDepth()
        {
            return beginSampleMemoryStack.Count;
        }

        public static void PopAllSampleWhenLateUpdate(IntPtr luaState)
        {
            if (beginSampleMemoryStack.Count <= 0) return;
            
            Debug.LogError("stack not match, pop all sample");
            
            while(beginSampleMemoryStack.Count > 0)
            {
                EndSample(luaState);
            }
        }
        
        public static void EndSampleCortoutine(IntPtr luaState)
        {
            int oldDepth = (int)LuaDLL.lua_tonumber(luaState, 1);
            int newDepth = GetStackDepth();
            if (newDepth > oldDepth)
            {
                for (int i = 0, imax = newDepth - oldDepth; i < imax; i++)
                {
                    EndSample(luaState);
                }

                LuaDLL.lua_pushnumber(luaState, newDepth - oldDepth);
                LuaDLL.lua_replace(luaState, 1);
            }
            else
            {
                LuaDLL.lua_pushnumber(luaState, 0);
                LuaDLL.lua_replace(luaState, 1);
            }
        }
        
        public static void EndSample(IntPtr luaState)
        {
            if (!IsMainThread)
            {
                return;
            }

            if (beginSampleMemoryStack.Count <= 0)
            {
                Debug.LogError("stack not match, pop all sample");
                return;
            }
            Sample sample = beginSampleMemoryStack.Pop();
#if ENABLE_PROFILER && UNITY_2022_3_OR_NEWER
            sample.unityProfilerSampler?.End();
            sample.unityProfilerSampler = null;
#endif
            long nowMemoryCount = LuaLib.GetLuaMemory(luaState);
            long nowMonoCount = GC.GetTotalMemory(false);

            sample.costTime = (int)(getcurrentTime - sample.currentTime);
            var monoGC = nowMonoCount - sample.currentMonoMemory;
            var luaGC = nowMemoryCount - sample.currentLuaMemory;
            sample.currentLuaMemory = (int)nowMemoryCount;
            sample.currentMonoMemory = (int)nowMonoCount;
            sample.costLuaGC = (int)luaGC;
            sample.costMonoGC = (int)monoGC;
            
            sample.fahter = beginSampleMemoryStack.Count > 0 ? beginSampleMemoryStack.Peek() : null;
            //UnityEngine.Debug.Log(sample.name);
            if (beginSampleMemoryStack.Count == 0)
            {
                LuaDLL.ClearFreeSize();
                PublishSample(sample);
            }
            //释放掉被累加的Sample
            if (beginSampleMemoryStack.Count != 0 && sample.fahter == null)
            {
                sample.Restore();
            }
        }

        public static void SendFrameSample()
        {
            IntPtr state = _mainL;
            long memoryCount = 0;
            if (state != IntPtr.Zero)
            {
                int kilobytes = LuaDLL.lua_gc(state, LuaGCOptions.LUA_GCCOUNT, 0);
                memoryCount = Math.Max(0, kilobytes) * 1024L;
#if ENABLE_PROFILER && UNITY_2022_3_OR_NEWER
                if (kilobytes >= 0 && Profiler.enabled)
                {
                    int remainder = LuaDLL.lua_gc(state, LuaGCOptions.LUA_GCCOUNTB, 0);
                    if (remainder >= 0) RecordUnityMemory(memoryCount + remainder);
                }
#endif
            }
            PublishSample(Sample.Create(getcurrentTime, (int)memoryCount, ""));
        }

#if ENABLE_PROFILER && UNITY_2022_3_OR_NEWER
        private static unsafe void RecordUnityMemory(long bytes)
        {
            if (luaMemoryCounter == null)
                luaMemoryCounter = (long*)ProfilerUnsafeUtility.CreateCounterValue(out _, "Lua VM Used Memory", ProfilerCategory.Memory,
                    MarkerFlags.Default, (byte)ProfilerMarkerDataType.Int64, (byte)ProfilerMarkerDataUnit.Bytes, sizeof(long), ProfilerCounterOptions.None);

            // Flush only while a VM is observed. After it closes, there is no value for the frame.
            if (luaMemoryCounter == null) return;
            *luaMemoryCounter = bytes;
            ProfilerUnsafeUtility.FlushCounterValue(luaMemoryCounter);
        }
#endif

        private static void PublishSample(Sample sample)
        {
#if !UNITY_EDITOR
            // Recording through Unity does not connect the Lua Profiler's own client.
            if (!NetWorkMgr.isClose && NetWorkMgr.CheckIsConnected())
            {
                NetWorkMgr.SendCmd(sample);
                return;
            }
#else
            if (m_onReceiveSample != null)
            {
                m_onReceiveSample(sample);
                return;
            }
#endif
            sample.Restore();
        }

        #endregion

    }
}
#endif

