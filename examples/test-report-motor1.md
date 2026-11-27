# Motor 1 start/stop test

- PLC: PLC_1_SIM (CPU1511, 192.168.10.10/255.255.255.0)
- Date: 2026-11-27 15:34:15
- Scale factor: 1
- Result: **PASS** (6 passed, 0 failed, 645 ms)

| # | Step | Inputs written | Checked values | ms | Result |
|---|---|---|---|---|---|
| 1 | Idle: motor off |  | Motor1_Run=FALSE | 1 | PASS |
| 2 | Press START (HMI) | HMI_Start=1 | Motor1_Run=TRUE | 211 | PASS |
| 3 | Release START, seal-in holds | HMI_Start=0 | Motor1_Run=TRUE | 217 | PASS |
| 4 | Speed ramps to 1500 |  | Motor_Speed=1500 | 0 | PASS |
| 5 | Press STOP | HMI_Stop=1 | Motor1_Run=FALSE | 211 | PASS |
| 6 | Release STOP, speed back to 0 | HMI_Stop=0 | Motor_Speed=0 | 1 | PASS |
