# Project documentation: AI TEST

- File: `D:\TIA Projects\AI TEST\AI TEST.ap21`
- Generated: 2026-11-27 15:54 (TIA Portal V21, tia-portal-mcp)

## 1. Hardware configuration

| Device | Module | Slot | Order number | Firmware |
|---|---|---|---|---|
| PLC_1 | Rail_0 | 0 | 6ES7 590-1***0-0AA0 |  |
| PLC_1 | PLC_1 | 1 | 6ES7 511-1AL03-0AB0 | V4.0 |
| PLC_1 | DI_32 | 2 | 6ES7 521-1BL00-0AB0 | V2.2 |
| PLC_1 | DQ_32 | 3 | 6ES7 522-1BL01-0AB0 | V1.1 |

### Network (PROFINET / Industrial Ethernet)

| Device | Interface | IP address | Subnet mask | Subnet |
|---|---|---|---|---|
| PLC_1 | PROFINET interface_1 | 192.168.10.10 | 255.255.255.0 | PN/IE_1 |
| HMI_Unified | PROFINET Interface_1 | 192.168.10.30 | 255.255.255.0 | PN/IE_1 |
| HMI_Unified | PROFINET Interface_GBit | 192.168.1.2 | 255.255.255.0 |  |
| HMI_Comfort | PROFINET Interface_1 | 192.168.10.31 | 255.255.255.0 | PN/IE_1 |
| HMI_Comfort | HMI_Comfort.MPI/DP_CP_1 | 1 |  |  |
| HMI_Comfort2 | PROFINET Interface_1 | 192.168.10.32 | 255.255.255.0 | PN/IE_1 |
| HMI_Comfort2 | HMI_Comfort2.MPI/DP_CP_1 | 1 |  |  |

## 2. PLC PLC_1 (PLC_1)

### I/O list: Inputs (1)

| Tag | Address | Data type | Table | Comment |
|---|---|---|---|---|
| Start_PB | %I0.0 | Bool | Default tag table |  |

### I/O list: Outputs (1)

| Tag | Address | Data type | Table | Comment |
|---|---|---|---|---|
| Motor1_Run | %Q0.0 | Bool | Motors |  |

### I/O list: Memory (markers) (3)

| Tag | Address | Data type | Table | Comment |
|---|---|---|---|---|
| HMI_Start | %M10.0 | Bool | HMI |  |
| HMI_Stop | %M10.1 | Bool | HMI |  |
| Motor_Speed | %MD20 | Real | HMI |  |

### Program blocks (13)

| Block | Type | Number | Language | Group | Title | Used by |
|---|---|---|---|---|---|---|
| FB_Motor | FB | 1 | SCL | Line1/Motors |  | FB_LadDemo2, Main_Logic |
| FB_LadDemo | FB | 2 | LAD | LadDemo | FB_LadDemo | Main_Logic |
| FB_LadDemo2 | FB | 3 | LAD | LadDemo | FB_LadDemo2 | Main_Logic |
| FB_FbdSample | FB | 4 | FBD |  |  |  |
| FB_SdHand | FB | 5 | LAD |  |  |  |
| FC_Scale | FC | 1 | SCL | Line1/Analog |  |  |
| FC_Limit | FC | 2 | SCL | Line1/Analog |  | FB_LadDemo2 |
| DB_Motor1 | Instance DB | 1 | DB | Line1/Motors |  | Main_Logic |
| DB_LadDemo | Instance DB | 2 | DB | LadDemo |  | Main_Logic |
| DB_Motor3 | Instance DB | 3 | DB | LadDemo |  | FB_LadDemo2 |
| DB_LadDemo2 | Instance DB | 4 | DB | LadDemo |  | Main_Logic |
| Main | OB | 1 | LAD |  | "Main Program Sweep (Cycle)" |  |
| Main_Logic | OB | 123 | SCL |  | "Main Program Sweep (Cycle)" |  |

### PLC data types (UDT)

**UDT_Motor**

```
TYPE "UDT_Motor"
VERSION : 0.1
   STRUCT
      Cmd_Start : Bool;
      Cmd_Stop : Bool;
      Running : Bool;
      Fault : Bool;
      Speed_Set : Real := 1500.0;
      Speed_Act : Real;
   END_STRUCT;

END_TYPE
```

### Watch tables

- **WT_Motor1**: "Start_PB", "HMI_Start", "HMI_Stop", "Motor1_Run", "Motor_Speed", "DB_Motor1".Run, %MW100

### Unused objects

```
Unused objects in PLC_1: 6 of 19 checked
  block Main
  block Main_Logic
  block FB_SdHand
  block FB_FbdSample
  block FC_Scale
  type UDT_Motor
Note: OBs are called by the system, so an OB listed here is normal.
```

## 3. HMI

```
HMI: HMI_Unified [Unified] software HMI_RT_1
  Connection: HMI_Connection_1 -> PLC_1 192.168.10.10
  Start screen: Main
  Screen: Main (800x480)
    Circle Lamp_Run center(300,150) r=40
    Text Title @(20,15) 500x40
    Button Btn_Start @(40,100) 160x60
    Button Btn_Stop @(40,190) 160x60
    IOField IO_Speed @(380,120) 160x50
    Bar Bar_Speed @(580,90) 60x300
    Button Btn_Diag @(630,400) 150x60
    Text Lbl_Running @(250,210) 140x30
  Screen: Diag (800x480)
    AlarmControl Alarms @(10,10) 780x200
    Button Btn_Back @(630,400) 150x60
    TrendControl Trend_Speed @(10,220) 600x250
  Tag: Start | Bool | HMI_Connection_1: HMI_Start
  Tag: Stop | Bool | HMI_Connection_1: HMI_Stop
  Tag: Run | Bool | HMI_Connection_1: Motor1_Run
  Tag: Speed | Real | HMI_Connection_1: Motor_Speed
HMI: HMI_Comfort [Comfort/Advanced] software HMI_RT_2
  Connection: HMI_Connection_2 -> PLC_1 192.168.10.10
  Screen: Probe_Screen
  Screen: Main
  Screen: Probe_X
  Screen: Probe_V
  Tag table: Default tag table (4 tags)
    Start
    Stop
    Run
    Speed
HMI: HMI_Comfort2 [Comfort/Advanced] software HMI_RT_3
  Connection: HMI_Connection_3 -> PLC_1 192.168.10.10
  Screen: Details
  Screen: Main
  Tag table: Default tag table (4 tags)
    Start
    Stop
    Run
    Speed
```

