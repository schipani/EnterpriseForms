#!/bin/sh
# C1 matrix. Each run: 5 s warm-up + 30 s measured.
P=./venv/Scripts/python
for r in 1 2; do $P c1_throughput.py proposed 200 10 30 proposed_h200_r$r; $P c1_throughput.py proposed 400 10 30 proposed_h400_r$r; done
$P c1_throughput.py naive 200 10 30 naive_h200
$P c1_throughput.py naive 400 10 30 naive_h400
$P c1_throughput.py share 200 10 30 share_h200
$P c1_throughput.py share 400 10 30 share_h400
$P c1_throughput.py proposed 400 30 30 proposed_h400_rate30
